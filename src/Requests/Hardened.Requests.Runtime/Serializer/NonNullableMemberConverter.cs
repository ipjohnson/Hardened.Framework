using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Hardened.Requests.Abstract.Serializer;

namespace Hardened.Requests.Runtime.Serializer;

/// <summary>
/// Refuses an explicit <c>null</c> for a member a contract declares optional and not nullable.
/// </summary>
/// <remarks>
/// <para>
/// Optional and not nullable means the member may be absent, and holds its type when present. The
/// generated member is nullable in C#, because an absent member has to land somewhere, so nothing
/// after the read can tell <c>{}</c> from <c>{"dueAt":null}</c>. The reader is the one place that
/// sees the token. The OpenAPI generator puts this converter on such a member.
/// </para>
/// <para>
/// The refusal is <see cref="UndeclaredValue.Refuse{T}"/>, so the request deserializer reads past
/// it and reports it beside the body's other failures, under the member's path.
/// </para>
/// <para>
/// Every other token is read with the member type's own metadata. That read starts a path of its
/// own, so a failure inside it is rethrown without one, and the part of the path below the member
/// is kept on the exception. System.Text.Json then gives it the member's path, and the request
/// deserializer joins the two. A failure two levels below a body reads <c>body.address.floor</c>,
/// as it did before the member had a converter.
/// </para>
/// </remarks>
public sealed class NonNullableMemberConverter<T> : JsonConverter<T>
{
    public override bool HandleNull => true;

    public override T? Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options
    )
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return UndeclaredValue.Refuse<T>(NonNullableMember.Message);
        }

        try
        {
            return JsonSerializer.Deserialize(ref reader, TypeInfo(options));
        }
        catch (JsonException below) when (below.Path is not null)
        {
            throw NonNullableMember.Relocated(below);
        }
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();

            return;
        }

        JsonSerializer.Serialize(writer, value, TypeInfo(options));
    }

    private static JsonTypeInfo<T> TypeInfo(JsonSerializerOptions options) =>
        (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));
}

/// <summary>
/// The parts of <see cref="NonNullableMemberConverter{T}"/> that do not depend on the member's type.
/// </summary>
internal static class NonNullableMember
{
    internal const string Message = "The value may not be null.";

    private const string BelowMember = "Hardened.PathBelowMember";

    /// <summary>
    /// <paramref name="exception"/>'s path, with the part below a member that has this converter.
    /// </summary>
    internal static string? PathOf(JsonException exception) =>
        exception.Path is { } path && exception.Data[BelowMember] is string below
            ? path + below
            : exception.Path;

    /// <summary>
    /// A failure from the member's own read, without a path, so System.Text.Json gives it the
    /// member's.
    /// </summary>
    /// <remarks>
    /// An undeclared value stays an <see cref="UndeclaredValueException"/>, because that type is
    /// what the request deserializer reads past.
    /// </remarks>
    internal static JsonException Relocated(JsonException below)
    {
        var path = PathOf(below)!;
        var message = WithoutPosition(below.Message, below.Path!);

        JsonException relocated =
            below is UndeclaredValueException
                ? new UndeclaredValueException(message)
                : new JsonException(message, below.InnerException);

        if (path.Length > 1)
        {
            relocated.Data[BelowMember] = path.Substring(1);
        }

        return relocated;
    }

    /// <summary>
    /// The message without the position System.Text.Json appends, which names the inner read's path
    /// rather than the body's.
    /// </summary>
    private static string WithoutPosition(string message, string path)
    {
        var suffix = message.LastIndexOf(
            " Path: " + path + " | LineNumber: ",
            StringComparison.Ordinal
        );

        return suffix == -1 ? message : message.Substring(0, suffix);
    }
}
