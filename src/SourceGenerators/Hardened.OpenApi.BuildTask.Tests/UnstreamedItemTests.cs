using System.Linq;
using System.Threading;
using Hardened.Generation.Models;
using Hardened.Idl;
using Hardened.Idl.Filtering;
using Hardened.OpenApi.SourceGenerator;
using Xunit;

namespace Hardened.OpenApi.BuildTask.Tests;

/// <summary>
/// <c>HOAT040</c>: an <c>itemSchema</c> that generates no stream, and the choices of references
/// that do.
/// </summary>
/// <remarks>
/// Whether the generated stream compiles is asserted in Hardened.OpenApi.SourceGenerator.Tests.
/// </remarks>
public class UnstreamedItemTests
{
    private const string Components = """
        components:
          schemas:
            Opened:
              type: object
              properties:
                door: { type: string }
            Closed:
              type: object
              properties:
                door: { type: string }
            DoorId: { type: string }
            Key: { type: integer }
            State: { type: string, enum: [open, shut] }
            Doors:
              type: array
              items: { $ref: '#/components/schemas/Opened' }
            Map:
              type: object
              additionalProperties: { type: string }
            Nothing: { description: Any value. }
            Either:
              anyOf:
                - $ref: '#/components/schemas/Opened'
                - $ref: '#/components/schemas/Closed'
            Hollow:
              oneOf:
                - $ref: '#/components/schemas/Doors'
                - $ref: '#/components/schemas/Map'
        """;

    private static string Content(string content, string status = "200") =>
        $$"""
            openapi: "3.2.0"
            info: { title: Doors, version: "1.0.0" }
            paths:
              /doors/watch:
                get:
                  tags: [Door]
                  operationId: watch
                  responses:
                    '{{status}}':
                      description: What the doors do.
                      content: {{content}}
            {{Components}}
            """;

    private static string Item(string item, string contentType = "text/event-stream") =>
        Content($"{{ {contentType}: {{ itemSchema: {item} }} }}");

    private static string Ref(string name) => $"{{ $ref: '#/components/schemas/{name}' }}";

    private static ServiceSpecModel Parse(string yaml)
    {
        var model = OpenApiSpecParser.Parse(yaml, "doors", CancellationToken.None);

        Assert.NotNull(model);

        return model!;
    }

    private static OperationModel Operation(ServiceSpecModel model) =>
        model.Services.Single().Operations.Single();

    private static SpecDiagnostics.Problem[] Problems(ServiceSpecModel model, string code) =>
        SpecDiagnostics.Find(model, "HOAT").Where(problem => problem.Code == code).ToArray();

    [VerifyTest]
    [Row("{ type: string }", "inline string")]
    [Row("{ type: integer }", "inline integer")]
    [Row("{ type: object, properties: { door: { type: string } } }", "inline object")]
    [Row("{ type: array, items: { type: string } }", "inline array")]
    [Row("{ description: Anything. }", "no type")]
    [Row("{ oneOf: [{ type: string }, { type: integer }] }", "inline")]
    [Row("{ allOf: [{ $ref: '#/components/schemas/Opened' }] }", "allOf")]
    [Row(
        "{ oneOf: [{ $ref: '#/components/schemas/Opened' }, { type: object }] }",
        "branch 2 of its oneOf is written inline"
    )]
    [Row(
        "{ anyOf: [{ type: string }, { $ref: '#/components/schemas/Opened' }] }",
        "branch 1 of its anyOf is written inline"
    )]
    [Row(
        "{ properties: { at: { type: string } }, oneOf: [{ $ref: '#/components/schemas/Opened' }] }",
        "properties"
    )]
    [Row("{ $ref: '#/components/schemas/DoorId' }", "'DoorId'")]
    [Row("{ $ref: '#/components/schemas/Doors' }", "'Doors'")]
    [Row("{ $ref: '#/components/schemas/Map' }", "'Map'")]
    [Row("{ $ref: '#/components/schemas/Nothing' }", "'Nothing'")]
    [Row("{ $ref: '#/components/schemas/Either' }", "'Either'")]
    [Row("{ $ref: '#/components/schemas/Hollow' }", "'Hollow'")]
    [Row(
        "{ oneOf: [{ $ref: '#/components/schemas/Opened' }, { $ref: '#/components/schemas/Doors' }] }",
        "'Doors'"
    )]
    [Row(
        "{ oneOf: [{ $ref: '#/components/schemas/Opened' }, { $ref: '#/components/schemas/Nothing' }] }",
        "'Nothing'"
    )]
    [Row(
        "{ oneOf: [{ $ref: '#/components/schemas/Opened' }, { $ref: '#/components/schemas/Hollow' }] }",
        "'Hollow'"
    )]
    public void AnItemThatCannotStreamIsReported(string item, string reason)
    {
        var model = Parse(Item(item));
        var problem = Assert.Single(Problems(model, "HOAT040"));

        Assert.False(problem.Fatal);
        Assert.Contains("'watch'", problem.Message);
        Assert.Contains("text/event-stream", problem.Message);
        Assert.Contains(reason, problem.Message);

        Assert.Null(Operation(model).ItemSchemaRef);
        Assert.DoesNotContain(model.Schemas, schema => schema.Name == "WatchEvent");
    }

    [VerifyTest]
    [Row("Opened")]
    [Row("State")]
    public void AReferenceToOneSchemaIsTheItem(string name)
    {
        var model = Parse(Item(Ref(name)));

        Assert.Empty(Problems(model, "HOAT040"));
        Assert.Equal("#/components/schemas/" + name, Operation(model).ItemSchemaRef);
        Assert.DoesNotContain(model.Schemas, schema => schema.Name == "WatchEvent");
    }

    /// <summary>One branch is not a choice, so the item is the schema it names.</summary>
    [VerifyTest]
    [Row("{ oneOf: [{ $ref: '#/components/schemas/Opened' }] }")]
    [Row("{ anyOf: [{ $ref: '#/components/schemas/Opened' }, { type: 'null' }] }")]
    public void AChoiceOfOneReferenceIsThatSchema(string item)
    {
        var model = Parse(Item(item));

        Assert.Empty(Problems(model, "HOAT040"));
        Assert.Equal("#/components/schemas/Opened", Operation(model).ItemSchemaRef);
    }

    /// <summary>A reference to a primitive generates no type, so the branch is the primitive.</summary>
    [VerifyTest]
    public void AChoiceMayNameAPrimitiveComponent()
    {
        var model = Parse(Item($"{{ oneOf: [{Ref("Opened")}, {Ref("DoorId")}] }}"));
        var choice = model.Schemas.Single(schema => schema.Name == "WatchEvent");

        Assert.Empty(Problems(model, "HOAT040"));
        Assert.Equal("#/components/schemas/WatchEvent", Operation(model).ItemSchemaRef);
        Assert.Equal(["#/components/schemas/Opened", null], choice.OneOf.Select(b => b.Ref));
        Assert.Equal([null, "string"], choice.OneOf.Select(b => b.Type));
    }

    /// <summary>
    /// <c>Opened</c> and <c>Closed</c> read alike, which only a payload being read would mind.
    /// </summary>
    [VerifyTest]
    public void AChoiceThatIsOnlyStreamedNeedsNoDiscriminator()
    {
        var model = Parse(Item($"{{ oneOf: [{Ref("Opened")}, {Ref("Closed")}] }}"));

        Assert.Empty(Problems(model, "HOAT022"));
        Assert.Equal("#/components/schemas/WatchEvent", Operation(model).ItemSchemaRef);
    }

    [VerifyTest]
    public void TheSlicerKeepsTheTypesOnlyTheStreamNames()
    {
        var model = Parse(Item($"{{ oneOf: [{Ref("Opened")}, {Ref("Closed")}] }}"));

        SpecSlicer.Apply(model, new SpecSlicer.Filter());

        Assert.Equal(
            ["Opened", "Closed", "WatchEvent"],
            model.Schemas.Select(schema => schema.Name)
        );
    }

    /// <summary>A name the document does not declare is an error, and one report is enough.</summary>
    [VerifyTest]
    public void ABranchThatNamesNothingIsTheDanglingReference()
    {
        var model = Parse(Item($"{{ oneOf: [{Ref("Opened")}, {Ref("Missing")}] }}"));

        Assert.Contains("Missing", Assert.Single(Problems(model, "HOAT027")).Message);
        Assert.Empty(Problems(model, "HOAT040"));
    }

    /// <summary>
    /// The method returns the JSON, which <c>SelectMediaType</c> prefers, so the stream beside it
    /// is described and not generated.
    /// </summary>
    [VerifyTest]
    public void AnItemBesideTheMediaTypeTheMethodReturnsIsReported()
    {
        var model = Parse(
            Content(
                $"{{ text/event-stream: {{ itemSchema: {Ref("Opened")} }}, "
                    + $"application/json: {{ schema: {Ref("Opened")} }} }}"
            )
        );

        var problem = Assert.Single(Problems(model, "HOAT040"));

        Assert.Contains("text/event-stream", problem.Message);
        Assert.Contains("application/json", problem.Message);
    }

    [VerifyTest]
    [Row("default")]
    [Row("404")]
    public void AnItemOutsideTheFirstSuccessIsReported(string status)
    {
        var model = Parse(
            Content($"{{ text/event-stream: {{ itemSchema: {Ref("Opened")} }} }}", status)
        );

        Assert.Contains($"'{status}'", Assert.Single(Problems(model, "HOAT040")).Message);
    }

    /// <summary>The handler writes the body itself, so it may write the stream too.</summary>
    [VerifyTest]
    [Row("{ text/event-stream: { itemSchema: { type: string } } }")]
    [Row(
        "{ text/event-stream: { itemSchema: { type: string } }, application/json: { schema: { type: string } } }"
    )]
    public void AnOperationThatWritesItsOwnBytesIsNotReported(string content)
    {
        var model = Parse(
            Content(content)
                .Replace(
                    "operationId: watch",
                    "operationId: watch\n      x-hardened-raw-bytes: true"
                )
        );

        Assert.True(Operation(model).RawBytesResponse);
        Assert.Empty(Problems(model, "HOAT040"));
    }

    /// <summary>An operation the slice dropped is not generated, so nothing is said of it.</summary>
    [VerifyTest]
    public void AnOperationTheSliceDropsIsNotReported()
    {
        var model = Parse(Item("{ type: string }"));

        SpecSlicer.Apply(model, new SpecSlicer.Filter { ExcludePaths = ["/doors/**"] });

        Assert.Empty(Problems(model, "HOAT040"));
    }

    [VerifyTest]
    public void TheTaskWarnsAndTheBuildSucceeds()
    {
        using var harness = new TaskHarness();

        var result = harness.Run(harness.WriteSpec("doors.yaml", Item("{ type: string }")));

        Assert.True(result.Succeeded, result.ErrorText);
        Assert.Equal(1, result.WarningCount("HOAT040"));
    }
}
