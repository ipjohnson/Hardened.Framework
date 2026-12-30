using System.Text.Json.Nodes;

namespace Hardened.OpenApi.SourceGenerator;

/// <summary>
/// The events of a <c>text/event-stream</c> <c>itemSchema</c> that describes each event whole: its
/// <c>event</c> name beside its <c>data</c>, rather than the <c>data</c> alone.
/// </summary>
/// <remarks>
/// <para>
/// Read from the document's JSON, because Microsoft.OpenApi 3.10.0 drops <c>contentSchema</c> and
/// <c>contentMediaType</c>. Neither is in <c>UnrecognizedKeywords</c> or <c>Extensions</c>.
/// </para>
/// <para>
/// An object whose <c>data</c> property has a <c>contentSchema</c> describes a whole event. Any
/// other object is a payload. Both are asked after a <c>$ref</c> is followed, so a component can be
/// an event or a choice of them. What encloses a choice applies to each of its branches, so the
/// properties the branches share can be written once beside the <c>oneOf</c>.
/// </para>
/// <para>
/// A reference into a file that only <c>LoadExternalRefs</c> reaches is not followed. A file the
/// project names is, because <see cref="ProjectDocuments"/> has already copied the component in.
/// </para>
/// </remarks>
internal sealed class WholeEventReader
{
    private const string SchemaPointer = "#/components/schemas/";

    private readonly JsonObject? _document;

    /// <param name="text">The document the OpenAPI reader read.</param>
    public WholeEventReader(string text)
    {
        // The second parse is only for a document that has the keyword.
        _document =
            text.IndexOf("contentSchema", StringComparison.Ordinal) < 0
                ? null
                : ProjectDocuments.Read(text);
    }

    /// <summary>One event: the component its data is, and its name where a <c>const</c> gives one.</summary>
    public sealed record Event(string Data, string? Name);

    /// <param name="Events">The events, in the order the document declares them.</param>
    /// <param name="Refusal">Why no stream is generated from them, as a clause after "because".</param>
    public sealed record Reading(IReadOnlyList<Event> Events, string? Refusal);

    /// <summary>
    /// The events one response streams, or null where its item is not described that way.
    /// </summary>
    public Reading? Read(string path, string httpMethod, string status, string contentType)
    {
        if (
            _document == null
            || !contentType.Equals("text/event-stream", StringComparison.OrdinalIgnoreCase)
        )
        {
            return null;
        }

        var pathItem = Follow((_document["paths"] as JsonObject)?[path]);
        var operation =
            pathItem?[httpMethod.ToLowerInvariant()]
            ?? (pathItem?["additionalOperations"] as JsonObject)?[httpMethod];
        var response = Follow(((operation as JsonObject)?["responses"] as JsonObject)?[status]);
        var mediaType = Follow((response?["content"] as JsonObject)?[contentType]);
        var schemas = new List<List<JsonObject>>();

        Branches(mediaType?["itemSchema"], new List<JsonObject>(), schemas);

        var whole = schemas.Count(schema =>
            Find(Property(schema, "data"), "contentSchema") != null
        );

        if (whole == 0)
        {
            return null;
        }

        return whole == schemas.Count
            ? ReadEvents(schemas)
            : Refuse(
                "its choice mixes whole events, whose data has a contentSchema, with schemas whose "
                    + "data has none"
            );
    }

    private Reading ReadEvents(List<List<JsonObject>> schemas)
    {
        var events = new List<Event>();

        for (var index = 0; index < schemas.Count; index++)
        {
            var schema = schemas[index];
            var data = Property(schema, "data");
            var name = Name(Property(schema, "event"));
            var label = Text(name) is { Length: > 0 } text
                ? $"'{text}'"
                : (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

            // SseFraming writes no event field for an empty name or one that spans lines.
            if (name != null && (Text(name) is not { Length: > 0 } single || SpansLines(single)))
            {
                return Refuse(
                    $"the const of its event {index + 1} is not a string of one line, which an "
                        + "event name is"
                );
            }

            if (
                Find(data, "contentMediaType") is { } mediaType
                && !(Text(mediaType) is { } declared && IsJson(declared))
            )
            {
                return Refuse(
                    $"the data of its event {label} has the contentMediaType '{mediaType}', which "
                        + "is not JSON"
                );
            }

            if (Find(data, "contentEncoding") != null)
            {
                return Refuse(
                    $"the data of its event {label} has a contentEncoding, and data is sent as JSON "
                        + "text"
                );
            }

            if (Component(Find(data, "contentSchema")) is not { } component)
            {
                return Refuse(
                    $"the contentSchema of its event {label} is not a $ref to a component schema"
                );
            }

            events.Add(new Event(component, Text(name)));
        }

        return new Reading(events, null);
    }

    private static Reading Refuse(string reason) => new(Array.Empty<Event>(), reason);

    private static bool SpansLines(string name) => name.IndexOfAny(new[] { '\r', '\n' }) >= 0;

    private static bool IsJson(string mediaType)
    {
        var essence = mediaType.Split(';')[0].Trim();

        return essence.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || essence.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The <c>const</c>, or the one value of an <c>enum</c>, which says the same.</summary>
    private static JsonNode? Name(List<JsonObject> property) =>
        Find(property, "const")
        ?? (Find(property, "enum") is JsonArray { Count: 1 } values ? values[0] : null);

    private static string? Component(JsonNode? contentSchema)
    {
        var reference = Text((contentSchema as JsonObject)?["$ref"]);

        if (
            reference == null
            || !reference.StartsWith(SchemaPointer, StringComparison.Ordinal)
            || reference.IndexOf('/', SchemaPointer.Length) >= 0
        )
        {
            return null;
        }

        return Unescape(reference.Substring(SchemaPointer.Length));
    }

    /// <summary>
    /// Each schema an item may be, as every object that describes it with the nearest first.
    /// </summary>
    private void Branches(JsonNode? node, List<JsonObject> enclosing, List<List<JsonObject>> into)
    {
        var own = new List<JsonObject>();

        Describe(node, own);

        // A component that offers itself as a branch adds nothing the second time.
        if (own.Exists(enclosing.Contains))
        {
            return;
        }

        var branches = own.SelectMany(schema => new[] { schema["oneOf"], schema["anyOf"] })
            .OfType<JsonArray>()
            .SelectMany(choice => choice)
            .Where(branch => Text((branch as JsonObject)?["type"]) != "null")
            .ToList();

        own.AddRange(enclosing);

        if (branches.Count == 0)
        {
            into.Add(own);
        }

        foreach (var branch in branches)
        {
            Branches(branch, own, into);
        }
    }

    /// <summary>A schema, what its <c>$ref</c> names, and each part of its <c>allOf</c>.</summary>
    private void Describe(JsonNode? node, List<JsonObject> into)
    {
        if (node is not JsonObject schema || into.Contains(schema))
        {
            return;
        }

        into.Add(schema);

        if (Text(schema["$ref"]) is { } reference)
        {
            Describe(At(reference), into);
        }

        if (schema["allOf"] is JsonArray parts)
        {
            foreach (var part in parts)
            {
                Describe(part, into);
            }
        }
    }

    private List<JsonObject> Property(List<JsonObject> schema, string name)
    {
        var described = new List<JsonObject>();

        foreach (var part in schema)
        {
            Describe((part["properties"] as JsonObject)?[name], described);
        }

        return described;
    }

    private static JsonNode? Find(List<JsonObject> schema, string keyword) =>
        schema.Select(part => part[keyword]).FirstOrDefault(value => value != null);

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private JsonObject? Follow(JsonNode? node)
    {
        var described = new List<JsonObject>();

        while (node is JsonObject found && !described.Contains(found))
        {
            if (Text(found["$ref"]) is not { } reference)
            {
                return found;
            }

            described.Add(found);
            node = At(reference);
        }

        return null;
    }

    /// <summary>What a pointer into this document names, or null.</summary>
    private JsonNode? At(string reference)
    {
        if (!reference.StartsWith("#/", StringComparison.Ordinal))
        {
            return null;
        }

        JsonNode? node = _document;

        foreach (var segment in reference.Substring(2).Split('/'))
        {
            var key = Unescape(segment);

            node = node switch
            {
                JsonObject parent => parent[key],
                JsonArray items
                    when int.TryParse(key, out var index) && index >= 0 && index < items.Count =>
                    items[index],
                _ => null,
            };
        }

        return node;
    }

    private static string Unescape(string segment) =>
        Uri.UnescapeDataString(segment).Replace("~1", "/").Replace("~0", "~");
}
