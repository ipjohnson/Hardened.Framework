using Hardened.Generation.Models;
using Hardened.OpenApi.SourceGenerator;
using Xunit;

namespace Hardened.OpenApi.BuildTask.Tests;

/// <summary>
/// A member the contract declares optional and not nullable refuses an explicit <c>null</c>.
/// </summary>
/// <remarks>
/// The trial's B-28: <c>{"dueAt":null}</c> against <c>dueAt: {type: string}</c> answered 201.
/// JSON Schema's <c>type: string</c> excludes null, and OpenAPI 3.0 admits it only with
/// <c>nullable: true</c>. An absent member is still accepted.
/// </remarks>
public class NullRefusalTests
{
    private static PropertyModel Member(string yaml, string name)
    {
        var model = OpenApiSpecParser.Parse(yaml, "helpdesk", CancellationToken.None);

        Assert.NotNull(model);

        return model!
            .Schemas.Single(s => s.Name == "NewTicket")
            .Properties.Single(p => p.Name == name);
    }

    private const string ThreeZero = """
        openapi: 3.0.0
        info: { title: Helpdesk, version: '1.0' }
        paths:
          /tickets:
            post:
              operationId: openTicket
              requestBody:
                required: true
                content:
                  application/json:
                    schema: { $ref: '#/components/schemas/NewTicket' }
              responses:
                '201': { description: opened }
        components:
          schemas:
            Priority:
              type: string
              enum: [low, high]
            Contact:
              type: object
              properties:
                email: { type: string }
            NewTicket:
              type: object
              required: [subject]
              properties:
                subject: { type: string }
                dueAt: { type: string, format: date-time }
                category: { type: string, nullable: true }
                priority: { $ref: '#/components/schemas/Priority' }
                contact:
                  nullable: true
                  allOf:
                    - $ref: '#/components/schemas/Contact'
                id: { type: string, readOnly: true }
                extra: {}
        """;

    private const string ThreeOne = """
        openapi: 3.1.0
        info: { title: Helpdesk, version: '1.0' }
        paths:
          /tickets:
            post:
              operationId: openTicket
              requestBody:
                required: true
                content:
                  application/json:
                    schema: { $ref: '#/components/schemas/NewTicket' }
              responses:
                '201': { description: opened }
        components:
          schemas:
            Contact:
              type: object
              properties:
                email: { type: string }
            NewTicket:
              type: object
              required: [subject]
              properties:
                subject: { type: string }
                dueAt: { type: string, format: date-time }
                category: { type: [string, 'null'] }
                contact:
                  anyOf:
                    - $ref: '#/components/schemas/Contact'
                    - type: 'null'
                channel:
                  anyOf:
                    - type: string
                    - type: 'null'
                tags:
                  type: array
                  items: { type: string }
                owner:
                  allOf:
                    - $ref: '#/components/schemas/Contact'
        """;

    [VerifyTest]
    public void AnOptionalStringUnderThreeZeroRefusesNull() =>
        Assert.True(Member(ThreeZero, "dueAt").RefusesNull);

    [VerifyTest]
    public void AnOptionalReferenceUnderThreeZeroRefusesNull() =>
        Assert.True(Member(ThreeZero, "priority").RefusesNull);

    [VerifyTest]
    public void NullableTrueUnderThreeZeroAcceptsNull() =>
        Assert.False(Member(ThreeZero, "category").RefusesNull);

    /// <summary>
    /// 3.0's spelling of a nullable reference, which has no type of its own beside the
    /// <c>allOf</c>.
    /// </summary>
    [VerifyTest]
    public void ANullableAllOfUnderThreeZeroAcceptsNull() =>
        Assert.False(Member(ThreeZero, "contact").RefusesNull);

    /// <summary>
    /// A required member is <c>[Required]</c>'s, which refuses null with the code <c>required</c>.
    /// </summary>
    [VerifyTest]
    public void ARequiredMemberIsLeftToRequired() =>
        Assert.False(Member(ThreeZero, "subject").RefusesNull);

    [VerifyTest]
    public void AReadOnlyMemberAcceptsNull() => Assert.False(Member(ThreeZero, "id").RefusesNull);

    /// <summary>A schema with no type permits any value, null included.</summary>
    [VerifyTest]
    public void AMemberWithNoTypeAcceptsNull() =>
        Assert.False(Member(ThreeZero, "extra").RefusesNull);

    [VerifyTest]
    public void AnOptionalStringUnderThreeOneRefusesNull() =>
        Assert.True(Member(ThreeOne, "dueAt").RefusesNull);

    [VerifyTest]
    public void AnOptionalArrayUnderThreeOneRefusesNull() =>
        Assert.True(Member(ThreeOne, "tags").RefusesNull);

    [VerifyTest]
    public void NullInTheTypeListUnderThreeOneAcceptsNull() =>
        Assert.False(Member(ThreeOne, "category").RefusesNull);

    /// <summary>
    /// 3.1's spelling of a nullable reference. The null branch is dropped from the choice, and it
    /// still makes the member nullable.
    /// </summary>
    [VerifyTest]
    public void ANullBranchUnderThreeOneAcceptsNull()
    {
        var contact = Member(ThreeOne, "contact");

        Assert.True(contact.IsNullable);
        Assert.False(contact.RefusesNull);
        Assert.False(Member(ThreeOne, "channel").RefusesNull);
    }

    /// <summary>
    /// A member typed only by a composition accepts null under either banner. The 3.0 reader drops
    /// a <c>nullable: true</c> written beside one, so the build cannot see whether it was there.
    /// </summary>
    [VerifyTest]
    public void AMemberTypedOnlyByAllOfAcceptsNull() =>
        Assert.False(Member(ThreeOne, "owner").RefusesNull);

    private static PropertyModel Refusing(string name, string type, string? format = null) =>
        new()
        {
            Name = name,
            Type = type,
            Format = format,
            NullMustBeDeclared = true,
        };

    private static SchemaModel Ticket(params PropertyModel[] properties) =>
        new()
        {
            Name = "NewTicket",
            Kind = SchemaKind.Object,
            Properties = properties.ToList(),
        };

    [VerifyTest]
    public void TheRecordNamesTheConverterOnARefusingMemberOnly()
    {
        var result = EmitterHarness.Schema(
            Ticket(
                Refusing("dueAt", "string", "date-time"),
                Refusing("count", "integer"),
                new PropertyModel { Name = "note", Type = "string" }
            )
        );

        Assert.Contains(
            "[property: JsonConverter(typeof(NonNullableMemberConverter<DateTimeOffset?>))]",
            result
        );
        Assert.Contains(
            "[property: JsonConverter(typeof(NonNullableMemberConverter<int?>))]",
            result
        );
        Assert.Contains("using Hardened.Requests.Runtime.Serializer;", result);
        Assert.Equal(2, result.Split("NonNullableMemberConverter<").Length - 1);
    }

    /// <summary>
    /// A reference type's type argument has no <c>?</c>: its annotation is not part of its type,
    /// and <c>typeof</c> refuses one.
    /// </summary>
    [VerifyTest]
    public void AReferenceTypesArgumentCarriesNoAnnotation()
    {
        var result = EmitterHarness.Schema(Ticket(Refusing("category", "string")));

        Assert.Contains(
            "[property: JsonConverter(typeof(NonNullableMemberConverter<string>))]",
            result
        );
    }

    [VerifyTest]
    public void TheResolverGivesTheSameMembersTheConverter()
    {
        var result = EmitterHarness.JsonTypeInfo(
            [
                Ticket(
                    Refusing("dueAt", "string", "date-time"),
                    new PropertyModel { Name = "note", Type = "string" }
                ),
            ],
            "helpdesk"
        );

        Assert.Contains(
            "Converter = new global::Hardened.Requests.Runtime.Serializer.NonNullableMemberConverter<global::System.DateTimeOffset?>(),",
            Section(result, "dueAt")
        );
        Assert.DoesNotContain("Converter =", Section(result, "note"));
    }

    /// <summary>
    /// Smithy, and a model built without the OpenAPI reader, keep accepting null.
    /// </summary>
    [VerifyTest]
    public void AMemberNotMarkedByTheReaderAcceptsNull()
    {
        var member = new PropertyModel { Name = "dueAt", Type = "string" };

        Assert.True(member.OmittedWhenNull);
        Assert.False(member.RefusesNull);
        Assert.DoesNotContain("NonNullableMemberConverter", EmitterHarness.Schema(Ticket(member)));
    }

    private static string Section(string source, string wireName)
    {
        var start = source.IndexOf(
            "PropertyName = \"" + wireName + "\"",
            System.StringComparison.Ordinal
        );

        Assert.True(start >= 0, wireName + " has no property info");

        var end = source.IndexOf("})", start, System.StringComparison.Ordinal);

        return source.Substring(start, end - start);
    }
}
