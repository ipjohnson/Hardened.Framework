using Hardened.Generation;
using Hardened.Generation.Models;
using Hardened.Idl;
using Hardened.Idl.Filtering;
using Hardened.OpenApi.SourceGenerator;
using Xunit;

namespace Hardened.OpenApi.BuildTask.Tests;

/// <summary>
/// An <c>itemSchema</c> that describes the whole event: where one is found, what is read from it,
/// and which ones are refused with <c>HOAT040</c>.
/// </summary>
/// <remarks>
/// Whether the generated event type compiles is asserted in Hardened.OpenApi.SourceGenerator.Tests.
/// </remarks>
public class WholeEventTests
{
    private const string Opened = "'#/components/schemas/Opened'";
    private const string Json = "contentMediaType: application/json";

    private const string Components = """
        components:
          pathItems:
            Watch:
              get:
                tags: [Door]
                operationId: watch
                responses:
                  '200': { $ref: '#/components/responses/Watched' }
          responses:
            Watched:
              description: What the doors do.
              content:
                text/event-stream:
                  itemSchema: { $ref: '#/components/schemas/DoorEvent' }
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
            Doors:
              type: array
              items: { $ref: '#/components/schemas/Opened' }
            Payload:
              contentMediaType: application/json
              contentSchema: { $ref: '#/components/schemas/Opened' }
            OpenedEvent:
              type: object
              properties:
                event: { const: opened }
                data: { $ref: '#/components/schemas/Payload' }
            ClosedEvent:
              allOf:
                - type: object
                  properties:
                    id: { type: string }
                - type: object
                  properties:
                    event: { type: string, enum: [closed] }
                    data: { contentSchema: { $ref: '#/components/schemas/Closed' } }
            DoorEvent:
              oneOf:
                - $ref: '#/components/schemas/OpenedEvent'
                - $ref: '#/components/schemas/ClosedEvent'
            Knot:
              oneOf:
                - $ref: '#/components/schemas/OpenedEvent'
                - $ref: '#/components/schemas/Knot'
        """;

    private static string Item(string item, string contentType = "text/event-stream") =>
        $$"""
            openapi: "3.2.0"
            info: { title: Doors, version: "1.0.0" }
            servers: [{ url: 'https://doors.example/v1' }]
            paths:
              /doors/watch:
                get:
                  tags: [Door]
                  operationId: watch
                  responses:
                    '200':
                      description: What the doors do.
                      content:
                        {{contentType}}:
                          itemSchema: {{item}}
            {{Components}}
            """;

    private static string Event(string? name, string data) =>
        $"{{ type: object, properties: {{ {(name == null ? "" : $"event: {{ const: {name} }}, ")}"
        + $"data: {{ {data} }} }} }}";

    private static string Of(string reference) => $"{Json}, contentSchema: {{ $ref: {reference} }}";

    private static ServiceSpecModel Parse(string yaml, bool applyServerBasePath = false)
    {
        var diagnostics = new List<string>();
        var model = OpenApiSpecParser.Parse(
            yaml,
            "doors",
            CancellationToken.None,
            applyServerBasePath,
            diagnostics
        );

        Assert.Empty(diagnostics);
        Assert.NotNull(model);

        return model!;
    }

    private static OperationModel Operation(ServiceSpecModel model) =>
        model.Services.Single().Operations.Single();

    /// <summary>The event type's branches, each as its data and its name.</summary>
    private static string[] Events(ServiceSpecModel model)
    {
        Assert.Empty(SpecDiagnostics.Find(model, "HOAT").Where(p => p.Code == "HOAT040"));
        Assert.Equal("#/components/schemas/WatchEvent", Operation(model).ItemSchemaRef);

        var type = model.Schemas.Single(schema => schema.Name == "WatchEvent");

        Assert.True(type.BranchesAreEvents);

        return type
            .OneOf.Select(branch =>
                (branch.Ref == null ? branch.Type : TypeMapper.GetRefName(branch.Ref))
                + " as "
                + branch.Name
            )
            .ToArray();
    }

    [VerifyTest]
    [Row("{ $ref: '#/components/schemas/DoorEvent' }", "Opened as opened, Closed as closed")]
    [Row("{ $ref: '#/components/schemas/OpenedEvent' }", "Opened as opened")]
    [Row("{ $ref: '#/components/schemas/Knot' }", "Opened as opened")]
    [Row(
        "{ anyOf: [{ $ref: '#/components/schemas/DoorEvent' }, { type: 'null' }] }",
        "Opened as opened, Closed as closed"
    )]
    public void AComponentCanBeAWholeEventOrAChoiceOfThem(string item, string events)
    {
        Assert.Equal(events, string.Join(", ", Events(Parse(Item(item)))));
    }

    [VerifyTest]
    public void AnEventIsFoundThroughEveryReferenceAboveIt()
    {
        var yaml = $$"""
            openapi: "3.2.0"
            info: { title: Doors, version: "1.0.0" }
            paths:
              /doors/{id}/watch: { $ref: '#/components/pathItems/Watch' }
            {{Components}}
            """;

        Assert.Equal(["Opened as opened", "Closed as closed"], Events(Parse(yaml)));
    }

    /// <summary>The specification's own example writes the shared properties once, beside the choice.</summary>
    [VerifyTest]
    public void WhatTheEventsShareCanBeWrittenBesideTheChoice()
    {
        var model = Parse(
            Item(
                $$"""
                { type: object, required: [data],
                  properties: { id: { type: string }, data: { type: string, {{Of(Opened)}} } },
                  oneOf: [{ properties: { event: { const: opened } } },
                          { properties: { event: { const: ajar } } },
                          {{Event(
                    "closed",
                    "contentSchema: { $ref: '#/components/schemas/Closed' }"
                )}}] }
                """.ReplaceLineEndings(
                    " "
                )
            )
        );

        Assert.Equal(["Opened as opened", "Opened as ajar", "Closed as closed"], Events(model));
    }

    [VerifyTest]
    public void AnEventWithNoConstHasNoName()
    {
        Assert.Equal(["Opened as "], Events(Parse(Item(Event(null, Of(Opened))))));
    }

    [VerifyTest]
    public void DataMayBeAPrimitiveComponent()
    {
        Assert.Equal(
            ["string as opened"],
            Events(Parse(Item(Event("opened", Of("'#/components/schemas/DoorId'")))))
        );
    }

    [VerifyTest]
    [Row("application/json; charset=utf-8")]
    [Row("Application/JSON")]
    [Row("application/vnd.door+json")]
    public void AJsonContentMediaTypeIsRead(string mediaType)
    {
        var data = Of(Opened).Replace("application/json", $"'{mediaType}'");

        Assert.Equal(["Opened as opened"], Events(Parse(Item(Event("opened", data)))));
    }

    [VerifyTest]
    public void AServerBasePathDoesNotHideTheEvent()
    {
        var model = Parse(Item(Event("opened", Of(Opened))), applyServerBasePath: true);

        Assert.Equal("/v1/doors/watch", Operation(model).Path);
        Assert.Equal(["Opened as opened"], Events(model));
    }

    [VerifyTest]
    public void AJsonDocumentIsReadTheSameWay()
    {
        var model = Parse(
            """
            { "openapi": "3.2.0", "info": { "title": "Doors", "version": "1" },
              "paths": { "/doors/watch": { "get": { "tags": ["Door"], "operationId": "watch",
                "responses": { "200": { "description": "Doors.", "content": { "text/event-stream": {
                  "itemSchema": { "type": "object", "properties": {
                    "event": { "const": "opened" },
                    "data": { "contentMediaType": "application/json",
                              "contentSchema": { "$ref": "#/components/schemas/Opened" } } } } } } } }
              } } },
              "components": { "schemas": { "Opened": { "type": "object",
                "properties": { "door": { "type": "string" } } } } } }
            """
        );

        Assert.Equal(["Opened as opened"], Events(model));
    }

    /// <summary>Only <c>contentSchema</c> names the type, so a slicer that missed it would drop it.</summary>
    [VerifyTest]
    public void TheSlicerKeepsTheDataAndDropsTheEventComponents()
    {
        var model = Parse(Item("{ $ref: '#/components/schemas/DoorEvent' }"));

        SpecSlicer.Apply(model, new SpecSlicer.Filter());

        Assert.Equal(
            ["Opened", "Closed", "WatchEvent"],
            model.Schemas.Select(schema => schema.Name)
        );
    }

    private static string Refusal(string item)
    {
        var model = Parse(Item(item));
        var problem = Assert.Single(
            SpecDiagnostics.Find(model, "HOAT").Where(found => found.Code == "HOAT040")
        );

        Assert.Contains("'watch'", problem.Message);
        Assert.Null(Operation(model).ItemSchemaRef);
        Assert.DoesNotContain(model.Schemas, schema => schema.Name == "WatchEvent");

        return problem.Message;
    }

    [VerifyTest]
    [Row("contentSchema: { type: object }", "contentSchema of its event 'opened' is not a $ref")]
    [Row("contentSchema: true", "is not a $ref")]
    [Row("contentSchema: { $ref: '#/paths' }", "is not a $ref to a component schema")]
    [Row(
        "contentMediaType: text/xml, contentSchema: { $ref: '#/components/schemas/Opened' }",
        "'text/xml', which is not JSON"
    )]
    [Row(
        "contentEncoding: base64, contentSchema: { $ref: '#/components/schemas/Opened' }",
        "contentEncoding"
    )]
    [Row("contentSchema: { $ref: '#/components/schemas/Doors' }", "'Doors'")]
    [Row("type: string", "inline object")]
    public void DataThatIsNotAComponentAsJsonIsRefused(string data, string reason)
    {
        Assert.Contains(reason, Refusal(Event("opened", data)));
    }

    /// <summary>The framing drops each of these, so the client would never see the name.</summary>
    [VerifyTest]
    [Row("''")]
    [Row("7")]
    [Row("\"two\\nlines\"")]
    public void ANameTheFramingDoesNotWriteIsRefused(string name)
    {
        Assert.Contains("the const of its event 1", Refusal(Event(name, Of(Opened))));
    }

    [VerifyTest]
    [Row("{ $ref: '#/components/schemas/Closed' }")]
    [Row("{ type: object, properties: { data: { type: string } } }")]
    public void AWholeEventBesideAPlainPayloadIsRefused(string payload)
    {
        Assert.Contains(
            "mixes whole events",
            Refusal($"{{ oneOf: [{Event("opened", Of(Opened))}, {payload}] }}")
        );
    }

    /// <summary>No conversion exists for a shared type, so nothing could send the unnamed one.</summary>
    [VerifyTest]
    [Row(null, "opened")]
    [Row("opened", null)]
    public void AnUnnamedEventThatSharesItsDataTypeIsRefused(string? first, string? second)
    {
        Assert.Contains(
            "two of its events carry 'Opened'",
            Refusal($"{{ oneOf: [{Event(first, Of(Opened))}, {Event(second, Of(Opened))}] }}")
        );
    }

    [VerifyTest]
    public void DataThatNamesNothingIsTheDanglingReference()
    {
        var model = Parse(Item(Event("opened", Of("'#/components/schemas/Missing'"))));
        var problems = SpecDiagnostics.Find(model, "HOAT").ToArray();

        Assert.Contains("Missing", Assert.Single(problems, p => p.Code == "HOAT027").Message);
        Assert.DoesNotContain(problems, problem => problem.Code == "HOAT040");
    }

    /// <summary>
    /// A line of NDJSON has no fields beside its payload, so the object is the payload.
    /// </summary>
    [VerifyTest]
    public void AnNdjsonItemIsAPayload()
    {
        var model = Parse(
            Item("{ $ref: '#/components/schemas/OpenedEvent' }", "application/x-ndjson")
        );

        Assert.Equal("#/components/schemas/OpenedEvent", Operation(model).ItemSchemaRef);
    }

    /// <summary>
    /// The data's schema, and an event that names its own file's schema, both in another file.
    /// </summary>
    [VerifyTest]
    public void ASchemaInAnotherFileIsTheData()
    {
        using var harness = new TaskHarness();
        var shared = harness.WriteSpec(
            "shared.yaml",
            $"openapi: \"3.2.0\"\ninfo: {{ title: Shared, version: \"1\" }}\npaths: {{}}\n{Components}"
        );
        var doors = harness.WriteSpec(
            "doors.yaml",
            Item(
                $"{{ oneOf: [{Event("opened", Of("'shared.yaml#/components/schemas/Opened'"))}, "
                    + "{ $ref: 'shared.yaml#/components/schemas/ClosedEvent' }] }"
            )[..^Components.Length]
        );

        var result = harness.Run(doors, shared);

        Assert.True(result.Succeeded, result.ErrorText);
        Assert.Equal(0, result.WarningCount("HOAT040"));

        var emitted = File.ReadAllText(harness.SourcePathFor("doors.yaml"));

        Assert.Contains("WatchEvent Opened(", emitted);
        Assert.Contains("WatchEvent Closed(", emitted);
        Assert.Contains("record Opened(", emitted);
        Assert.Contains("record Closed(", emitted);
    }
}
