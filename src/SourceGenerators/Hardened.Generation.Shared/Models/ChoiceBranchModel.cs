namespace Hardened.Generation.Models;

/// <summary>
/// One branch of a <see cref="SchemaKind.OneOf"/> schema or of a property that offers a choice.
/// </summary>
internal class ChoiceBranchModel : IEquatable<ChoiceBranchModel>
{
    public string? Ref { get; set; }

    public string? Type { get; set; }

    public string? Format { get; set; }

    /// <summary>
    /// The component a whole event's <c>contentSchema</c> names, where that component is a
    /// primitive. Null for every other branch.
    /// </summary>
    /// <remarks>
    /// Beside <see cref="Type"/> and not in <see cref="Ref"/>, because the component generates no
    /// type. The served document names it, so that the document is read back as the same event.
    /// </remarks>
    public string? PrimitiveRef { get; set; }

    /// <summary>
    /// The name the description gives this branch, or null where it gives none.
    /// </summary>
    /// <remarks>
    /// A Smithy union names every member, and a streamed union writes that name as the
    /// <c>event:</c> field beside each item, which is what tells a client which member arrived. An
    /// OpenAPI <c>oneOf</c> of references has nothing to put here. An <c>itemSchema</c> that
    /// describes the whole event names it with the <c>const</c> of its <c>event</c>.
    /// </remarks>
    public string? Name { get; set; }

    /// <summary>
    /// The method a streamed union builds this event with, or null where the branch has no
    /// <see cref="Name"/>.
    /// </summary>
    /// <remarks>
    /// Given by <c>NameAllocator</c> and read by <c>OneOfEmitter</c>, both in the build task, so it
    /// is not written to the intermediate file.
    /// </remarks>
    public string? MethodName { get; set; }

    /// <summary>
    /// The branch as one string, for the intermediate file: a reference, or <c>=type:format</c>
    /// with the <see cref="PrimitiveRef"/> after it when it has one, and with <c>|name</c> after
    /// either when the branch is named.
    /// </summary>
    public string Encoded =>
        (Ref ?? "=" + Type + (Format == null ? "" : ":" + Format) + PrimitiveRef)
        + (Name == null ? "" : "|" + Name);

    public static ChoiceBranchModel Decode(string encoded)
    {
        string? name = null;

        // The first, because an event's name may hold one and a reference or a type does not.
        var bar = encoded.IndexOf('|');

        if (bar >= 0)
        {
            name = Empty(encoded.Substring(bar + 1));
            encoded = encoded.Substring(0, bar);
        }

        if (!encoded.StartsWith("=", StringComparison.Ordinal))
        {
            return new ChoiceBranchModel { Ref = encoded, Name = name };
        }

        var body = encoded.Substring(1);
        string? primitive = null;
        var component = body.IndexOf("#/", StringComparison.Ordinal);

        if (component >= 0)
        {
            primitive = body.Substring(component);
            body = body.Substring(0, component);
        }

        var colon = body.IndexOf(':');

        return colon < 0
            ? new ChoiceBranchModel
            {
                Type = Empty(body),
                PrimitiveRef = primitive,
                Name = name,
            }
            : new ChoiceBranchModel
            {
                Type = Empty(body.Substring(0, colon)),
                Format = Empty(body.Substring(colon + 1)),
                PrimitiveRef = primitive,
                Name = name,
            };
    }

    private static string? Empty(string value) => value.Length == 0 ? null : value;

    public bool Equals(ChoiceBranchModel? other) =>
        other is not null
        && Ref == other.Ref
        && Type == other.Type
        && Format == other.Format
        && PrimitiveRef == other.PrimitiveRef
        && Name == other.Name;

    public override bool Equals(object? obj) => Equals(obj as ChoiceBranchModel);

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = Ref?.GetHashCode() ?? 0;
            hash = (hash * 397) ^ (Type?.GetHashCode() ?? 0);
            hash = (hash * 397) ^ (Format?.GetHashCode() ?? 0);
            hash = (hash * 397) ^ (PrimitiveRef?.GetHashCode() ?? 0);
            return (hash * 397) ^ (Name?.GetHashCode() ?? 0);
        }
    }
}
