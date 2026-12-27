using System.Buffers;
using System.Text.Json;

namespace Hardened.Requests.Runtime.Validation;

/// <summary>
/// The members of a contract's own validation body, filled from a <see cref="RequestValidationError"/>.
/// </summary>
/// <remarks>
/// <para>
/// An operation that declares a body at its validation status answers a validation failure with
/// that body rather than <see cref="RequestValidationError"/>, because the document publishes the
/// declared body there. The generated conversion for that status calls these to put the field
/// errors into it: an <c>errors</c> array or map where the body declares one, and the summary in
/// <c>detail</c> where it does not.
/// </para>
/// <para>
/// Each method answers a new instance. The declared body a refusal otherwise writes is shared for
/// the life of the process, and these hold the caller's own request.
/// </para>
/// </remarks>
public static class DeclaredValidationBody
{
    /// <summary>
    /// Every field error as one sentence each, such as <c>label.name: name is required.</c>, joined
    /// with spaces. The error's <c>Detail</c> where there are no field errors.
    /// </summary>
    public static string Summary(RequestValidationError error)
    {
        if (error.Errors.Count == 0)
        {
            return error.Detail ?? "";
        }

        return string.Join(" ", error.Errors.Select(Line));
    }

    /// <summary>One entry per field error, as <see cref="Summary"/> writes each.</summary>
    /// <remarks>For an <c>errors</c> member that is an array of strings.</remarks>
    public static List<string> Lines(RequestValidationError error) =>
        error.Errors.Select(Line).ToList();

    /// <summary>One entry per field error, built by <paramref name="item"/>.</summary>
    /// <remarks>For an <c>errors</c> member that is an array of objects.</remarks>
    public static List<T> Items<T>(
        RequestValidationError error,
        Func<RequestValidationFieldError, T> item
    ) => error.Errors.Select(item).ToList();

    /// <summary>
    /// Each field's messages, joined with spaces, keyed by the field.
    /// </summary>
    /// <remarks>For an <c>errors</c> member that is a map of strings.</remarks>
    public static Dictionary<string, string> MessagesByField(RequestValidationError error)
    {
        var messages = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var field in error.Errors)
        {
            messages[field.Field] = messages.TryGetValue(field.Field, out var earlier)
                ? earlier + " " + field.Message
                : field.Message;
        }

        return messages;
    }

    /// <summary>
    /// Each field's messages as a JSON array of strings, keyed by the field.
    /// </summary>
    /// <remarks>
    /// The shape of ASP.NET Core's <c>ValidationProblemDetails.errors</c>. A map whose values are
    /// arrays generates as <c>Dictionary&lt;string, JsonElement&gt;</c>, so each value is written
    /// here as the array it is on the wire.
    /// </remarks>
    public static Dictionary<string, JsonElement> MessageArraysByField(RequestValidationError error)
    {
        var grouped = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var field in error.Errors)
        {
            if (!grouped.TryGetValue(field.Field, out var messages))
            {
                messages = new List<string>();
                grouped[field.Field] = messages;
            }

            messages.Add(field.Message);
        }

        var arrays = new Dictionary<string, JsonElement>(grouped.Count, StringComparer.Ordinal);

        foreach (var entry in grouped)
        {
            arrays[entry.Key] = StringArray(entry.Value);
        }

        return arrays;
    }

    private static string Line(RequestValidationFieldError field) =>
        field.Field.Length == 0 ? field.Message : field.Field + ": " + field.Message;

    private static JsonElement StringArray(List<string> values)
    {
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();

            foreach (var value in values)
            {
                writer.WriteStringValue(value);
            }

            writer.WriteEndArray();
        }

        using var document = JsonDocument.Parse(buffer.WrittenMemory);

        return document.RootElement.Clone();
    }
}
