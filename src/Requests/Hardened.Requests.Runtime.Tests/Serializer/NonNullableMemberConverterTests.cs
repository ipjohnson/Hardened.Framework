using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Abstract.Headers;
using Hardened.Requests.Abstract.Serializer;
using Hardened.Requests.Runtime.Configuration;
using Hardened.Requests.Runtime.Errors;
using Hardened.Requests.Runtime.Serializer;
using Hardened.Requests.Runtime.Tests.Support;
using Hardened.Requests.Runtime.Validation;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace Hardened.Requests.Runtime.Tests.Serializer;

/// <summary>
/// An explicit null for a member a contract declares optional and not nullable, through both JSON
/// request deserializers.
/// </summary>
/// <remarks>
/// The trial's B-28: <c>{"dueAt":null}</c> against a member declared <c>type: string</c> answered
/// 201. The member may be absent, and holds a string when present.
/// </remarks>
public class NonNullableMemberConverterTests
{
    public sealed record Ticket(
        [property: JsonPropertyName("subject")] string Subject,
        [property: JsonPropertyName("dueAt")]
        [property: JsonConverter(typeof(NonNullableMemberConverter<DateTimeOffset?>))]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            DateTimeOffset? DueAt = default,
        [property: JsonPropertyName("category")]
        [property: JsonConverter(typeof(NonNullableMemberConverter<string>))]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            string? Category = default,
        [property: JsonPropertyName("note")] string? Note = default,
        [property: JsonPropertyName("address")]
        [property: JsonConverter(typeof(NonNullableMemberConverter<Address>))]
            Address? Address = default,
        [property: JsonPropertyName("lines")]
        [property: JsonConverter(typeof(NonNullableMemberConverter<List<Line>>))]
            List<Line>? Lines = default,
        [property: JsonPropertyName("colors")]
        [property: JsonConverter(typeof(NonNullableMemberConverter<List<Color>>))]
            List<Color>? Colors = default
    );

    public sealed record Address(
        [property: JsonPropertyName("floor")] int Floor,
        [property: JsonPropertyName("street")]
        [property: JsonConverter(typeof(NonNullableMemberConverter<string>))]
            string? Street = default
    );

    public sealed record Line(
        [property: JsonPropertyName("sku")] [property: JsonRequired] string Sku,
        [property: JsonPropertyName("quantity")] int Quantity = 1
    );

    [JsonConverter(typeof(ColorConverter))]
    public enum Color
    {
        Red,
        Blue,
    }

    public sealed class ColorConverter : JsonConverter<Color>
    {
        public override Color Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options
        )
        {
            var value = reader.GetString();

            return value switch
            {
                "red" => Color.Red,
                "blue" => Color.Blue,
                _ => UndeclaredValue.Refuse<Color>(
                    "'" + value + "' is not a value Color declares."
                ),
            };
        }

        public override void Write(
            Utf8JsonWriter writer,
            Color value,
            JsonSerializerOptions options
        ) => writer.WriteStringValue(value == Color.Red ? "red" : "blue");
    }

    private static IOptions<IJsonSerializerConfiguration> Config() =>
        Options.Create<IJsonSerializerConfiguration>(
            new JsonSerializerConfiguration
            {
                DeSerializerOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web),
            }
        );

    private static IRequestDeserializer DeserializerNamed(string name) =>
        name switch
        {
            nameof(SystemTextJsonRequestDeserializer) => new SystemTextJsonRequestDeserializer(
                Config(),
                Array.Empty<IJsonTypeInfoResolver>()
            ),
            nameof(AotRequestDeserializer) => new AotRequestDeserializer(
                Config(),
                NullLogger<AotRequestDeserializer>.Instance,
                new IJsonTypeInfoResolver[] { new DefaultJsonTypeInfoResolver() }
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "unknown deserializer"),
        };

    public static IEnumerable<string> DeserializerNames =>
        new List<string>()
        {
            nameof(SystemTextJsonRequestDeserializer),
            nameof(AotRequestDeserializer),
        };

    private static Task<Ticket?> Read(string deserializerName, string json)
    {
        var context = Pipeline.Context(method: "POST", body: Encoding.UTF8.GetBytes(json));

        context.Request.Headers[KnownHeaders.ContentType] = new StringValues("application/json");

        return DeserializerNamed(deserializerName).DeserializeRequestBody<Ticket>(context).AsTask();
    }

    private static async Task<BodyBindingException> Refused(string deserializerName, string json) =>
        await Assert.ThrowsAsync<BodyBindingException>(() => Read(deserializerName, json));

    private static IEnumerable<(string, string)> FieldsAndCodes(BodyBindingException failure) =>
        failure.ValidationResult.Errors.Select(error => (error.Field, error.Code));

    /// <summary>
    /// The null is refused under the member's path, and the rest of the body is read past it.
    /// </summary>
    [VerifyTest]
    [RowSource(nameof(DeserializerNames), DeterministicReplay = true)]
    public async Task AnExplicitNullIsRefusedUnderTheMembersPath(string deserializerName)
    {
        var failure = await Refused(deserializerName, """{"subject":"s","dueAt":null}""");

        var error = Assert.Single(failure.ValidationResult.Errors);

        Assert.Equal("body.dueAt", error.Field);
        Assert.Equal("invalid", error.Code);
        Assert.Equal("The value may not be null.", error.Message);
        Assert.Equal("s", Assert.IsType<Ticket>(failure.Body).Subject);
    }

    /// <summary>
    /// Every refused null is named in one answer, beside an undeclared value.
    /// </summary>
    [VerifyTest]
    [RowSource(nameof(DeserializerNames), DeterministicReplay = true)]
    public async Task EveryRefusedNullIsReportedAtOnce(string deserializerName)
    {
        var failure = await Refused(
            deserializerName,
            """{"subject":"s","dueAt":null,"category":null,"colors":["red","pink"]}"""
        );

        Assert.Equal(
            new[]
            {
                ("body.dueAt", "invalid"),
                ("body.category", "invalid"),
                ("body.colors[1]", "invalid"),
            },
            FieldsAndCodes(failure)
        );
    }

    [VerifyTest]
    [RowSource(nameof(DeserializerNames), DeterministicReplay = true)]
    public async Task AnAbsentMemberIsAccepted(string deserializerName)
    {
        var ticket = await Read(deserializerName, """{"subject":"s"}""");

        Assert.Null(ticket!.DueAt);
        Assert.Null(ticket.Category);
        Assert.Null(ticket.Address);
    }

    /// <summary>
    /// A member without the converter keeps accepting null, which is what a nullable member does.
    /// </summary>
    [VerifyTest]
    [RowSource(nameof(DeserializerNames), DeterministicReplay = true)]
    public async Task AMemberWithoutTheConverterAcceptsNull(string deserializerName)
    {
        var ticket = await Read(deserializerName, """{"subject":"s","note":null}""");

        Assert.Null(ticket!.Note);
    }

    [VerifyTest]
    [RowSource(nameof(DeserializerNames), DeterministicReplay = true)]
    public async Task AValueIsReadAsItsType(string deserializerName)
    {
        var ticket = await Read(
            deserializerName,
            """
            {"subject":"s","dueAt":"2030-01-01T00:00:00Z","category":"billing",
             "address":{"floor":3,"street":"High"},"lines":[{"sku":"A","quantity":2}],
             "colors":["blue"]}
            """
        );

        Assert.Equal(new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero), ticket!.DueAt);
        Assert.Equal("billing", ticket.Category);
        Assert.Equal(new Address(3, "High"), ticket.Address);
        Assert.Equal(new Line("A", 2), Assert.Single(ticket.Lines!));
        Assert.Equal(new[] { Color.Blue }, ticket.Colors);
    }

    /// <summary>
    /// A value of the wrong type names the member, as it did before the member had a converter.
    /// </summary>
    [VerifyTest]
    [RowSource(nameof(DeserializerNames), DeterministicReplay = true)]
    public async Task AValueOfTheWrongTypeNamesTheMember(string deserializerName)
    {
        var failure = await Assert.ThrowsAsync<JsonException>(() =>
            Read(deserializerName, """{"subject":"s","category":5}""")
        );

        Assert.Equal("$.category", NonNullableMember.PathOf(failure));
    }

    /// <summary>
    /// A failure inside the member's own value keeps the path below the member.
    /// </summary>
    [VerifyTest]
    [RowSource(nameof(DeserializerNames), DeterministicReplay = true)]
    public async Task AFailureBelowTheMemberKeepsItsPath(string deserializerName)
    {
        var failure = await Assert.ThrowsAsync<JsonException>(() =>
            Read(deserializerName, """{"subject":"s","address":{"floor":"high"}}""")
        );

        Assert.Equal("$.address.floor", NonNullableMember.PathOf(failure));
        Assert.Equal("The JSON value could not be converted to System.Int32.", failure.Message);
    }

    /// <summary>
    /// A missing required member of an array element is named under its index, as
    /// <c>body.lines[1].sku</c>.
    /// </summary>
    [VerifyTest]
    [RowSource(nameof(DeserializerNames), DeterministicReplay = true)]
    public async Task AMissingMemberOfAnElementIsNamedUnderItsIndex(string deserializerName)
    {
        var failure = await Assert.ThrowsAsync<JsonException>(() =>
            Read(deserializerName, """{"subject":"s","lines":[{"sku":"A"},{"quantity":2}]}""")
        );

        var (status, model) = new ExceptionToModelConverter().ConvertExceptionToModel(
            Pipeline.Context(method: "POST"),
            failure
        );

        Assert.Equal(400, status);

        var error = Assert.Single(Assert.IsType<RequestValidationError>(model).Errors!);

        Assert.Equal("body.lines[1].sku", error.Field);
        Assert.Equal("required", error.Code);
    }

    /// <summary>
    /// A null refused two members down, and an undeclared value inside a member that has the
    /// converter, are named at their own paths.
    /// </summary>
    [VerifyTest]
    [RowSource(nameof(DeserializerNames), DeterministicReplay = true)]
    public async Task ARefusalBelowTheMemberIsNamedAtItsOwnPath(string deserializerName)
    {
        var failure = await Refused(
            deserializerName,
            """{"subject":"s","address":{"floor":1,"street":null},"colors":["pink"]}"""
        );

        Assert.Equal(
            new[] { ("body.address.street", "invalid"), ("body.colors[0]", "invalid") },
            FieldsAndCodes(failure)
        );

        var ticket = Assert.IsType<Ticket>(failure.Body);

        Assert.Equal(1, ticket.Address!.Floor);
    }

    /// <summary>
    /// The converter writes a value as its type does, and a null member is still left out.
    /// </summary>
    [VerifyTest]
    public void AValueIsWrittenAsItsTypeAndANullIsLeftOut()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        var written = JsonSerializer.Serialize(
            new Ticket("s", Category: "billing", Address: new Address(2)),
            options
        );

        Assert.Equal(
            """{"subject":"s","category":"billing","note":null,"address":{"floor":2,"street":null},"lines":null,"colors":null}""",
            written
        );
    }
}
