using System.Text.Json;
using Hardened.Generation.Models;
using Hardened.SourceGeneration.Testing;
using Xunit;

namespace Hardened.OpenApi.SourceGenerator.Tests;

/// <summary>
/// An <c>itemSchema</c> that describes the whole event, so each event has its own name.
/// </summary>
/// <remarks>
/// The bytes are asserted in Hardened.IntegrationTests.OpenApi.SUT.Tests. Which items are read this
/// way, and which are refused, is asserted in Hardened.OpenApi.BuildTask.Tests.
/// </remarks>
public class NamedEventTests
{
    private const string First = "{ $ref: '#/components/schemas/DocFirst' }";
    private const string Second = "{ $ref: '#/components/schemas/DocSecond' }";

    private static string Event(string name, string data) =>
        $"{{ type: object, required: [event, data], properties: {{ event: {{ const: {name} }}, "
        + $"data: {{ contentMediaType: application/json, contentSchema: {data} }} }} }}";

    private static string OneOf(params string[] branches) =>
        $"{{ oneOf: [{string.Join(", ", branches)}] }}";

    private static string Spec(string item) =>
        $$"""
            openapi: "3.2.0"
            info: { title: Docs, version: "1.0" }
            paths:
              /docs/watch:
                get:
                  tags: [Doc]
                  operationId: watch
                  responses:
                    '200':
                      description: What happens to the docs.
                      content:
                        text/event-stream:
                          itemSchema: {{item}}
            components:
              schemas:
                DocFirst:
                  type: object
                  required: [text]
                  properties:
                    text: { type: string }
                DocSecond:
                  type: object
                  required: [text]
                  properties:
                    text: { type: string }
                DocId: { type: string, format: uuid }
            """;

    private static GeneratorResult Run(
        string item,
        string yields,
        Action<ServiceSpecModel>? configure = null
    ) =>
        OpenApiGenerator.Run(
            Spec(item),
            OpenApiGenerator.EntryPointWithHandler(
                $$"""
                [Handler]
                public class DocServiceImpl : IDocService {
                    public async IAsyncEnumerable<WatchEvent> Watch() {
                        await Task.Yield();

                        {{yields}}
                    }
                }
                """
            ),
            configure: configure
        );

    [VerifyTest]
    public void AHandlerYieldsEitherEventWithItsTypedData()
    {
        var generated = Run(
                OneOf(Event("first", First), Event("second", Second)),
                """
                yield return new DocFirst("a");
                yield return new DocSecond("b");
                yield return WatchEvent.First(new DocFirst("c"));
                yield return WatchEvent.Second(new DocSecond("d"), id: "42", retry: 5000);
                """
            )
            .AssertNoErrors()
            .SourceContaining("petstore.g.cs");

        Assert.Contains("record DocFirst(", generated);
        Assert.Contains("record DocSecond(", generated);
        Assert.Contains("CreateDocFirstTypeInfo", generated);
        Assert.Contains("CreateDocSecondTypeInfo", generated);
    }

    [VerifyTest]
    public void ASingleEventIsAnEventType()
    {
        Run(
                Event("first", First),
                """
                yield return new DocFirst("a");
                yield return WatchEvent.First(new DocFirst("b"), "7");
                """
            )
            .AssertNoErrors();
    }

    /// <summary>An event with no <c>const</c> has no method, so the conversion is how it is sent.</summary>
    [VerifyTest]
    public void AnEventWithNoNameIsReachedThroughTheConversion()
    {
        var generated = Run(
                OneOf(Event("first", First), Event("second", Second).Replace("const: second", "")),
                """
                yield return WatchEvent.First(new DocFirst("a"));
                yield return new DocSecond("b");
                """
            )
            .AssertNoErrors()
            .SourceContaining("petstore.g.cs");

        Assert.Contains("DocSecond value) : this(value, null, null, null)", generated);
        Assert.DoesNotContain("WatchEvent Second(", generated);
    }

    /// <summary>
    /// The conversion could not know which of the two names to send, so it is not there to call.
    /// </summary>
    [VerifyTest]
    public void TwoEventsWithOneDataTypeAreReachedByNameAlone()
    {
        var item = OneOf(Event("opened", First), Event("closed", First), Event("second", Second));

        Run(
                item,
                """
                yield return WatchEvent.Opened(new DocFirst("a"));
                yield return WatchEvent.Closed(new DocFirst("b"));
                yield return new DocSecond("c");
                """
            )
            .AssertNoErrors();

        var refused = Run(item, """yield return new DocFirst("a");""");

        Assert.Contains(refused.CompilationDiagnostics, diagnostic => diagnostic.Id == "CS0029");
    }

    /// <summary>
    /// A Smithy union with two members of one type converts to the first, as it did before it had
    /// a method for each, so a handler written against the conversion still compiles.
    /// </summary>
    [VerifyTest]
    public void ASmithyUnionKeepsTheConversionTwoMembersShare()
    {
        var generated = Run(
                OneOf(Event("opened", First), Event("closed", First)),
                """
                yield return new DocFirst("a");
                yield return new WatchEvent(new DocFirst("b"));
                yield return WatchEvent.Closed(new DocFirst("c"));
                """,
                model =>
                    model.Schemas.Single(schema => schema.Name == "WatchEvent").BranchesAreEvents =
                        false
            )
            .AssertNoErrors()
            .SourceContaining("petstore.g.cs");

        Assert.Contains(
            "WatchEvent(global::TestNamespace.Models.DocFirst value) : this(value, \"opened\", null, null)",
            generated
        );
    }

    /// <summary>One name over two payloads is one method with an overload for each.</summary>
    [VerifyTest]
    public void OneNameOverTwoDataTypesIsAnOverload()
    {
        Run(
                OneOf(Event("changed", First), Event("changed", Second)),
                """
                yield return WatchEvent.Changed(new DocFirst("a"));
                yield return WatchEvent.Changed(new DocSecond("b"), retry: 10);
                """
            )
            .AssertNoErrors();
    }

    [VerifyTest]
    [Row("value", "WatchEventValue")]
    [Row("Equals", "WatchEventEquals")]
    [Row("toString", "WatchEventToString")]
    [Row("get-type", "WatchEventGetType")]
    [Row("watchEvent", "WatchEventWatchEvent")]
    [Row("event", "Event")]
    [Row("data", "Data")]
    [Row("id", "Id")]
    [Row("doc.opened", "DocOpened")]
    [Row("'1st'", "_1st")]
    [Row("'say \"hi\" \\ | , bye'", "SayHiOrBye")]
    public void AMethodIsNamedForItsEventUnlessTheTypeHasThatMember(string name, string method)
    {
        Run(
                Event(name, First),
                $"yield return WatchEvent.{method}(new DocFirst(\"a\"), id: \"1\");"
            )
            .AssertNoErrors();
    }

    /// <summary>Names that differ only in what an identifier drops are still two events.</summary>
    [VerifyTest]
    public void TwoNamesThatReadAlikeGetAMethodEach()
    {
        Run(
                OneOf(Event("doc-opened", First), Event("doc.opened", First)),
                """
                yield return WatchEvent.DocOpened(new DocFirst("a"));
                yield return WatchEvent.WatchEventDocOpened(new DocFirst("b"));
                """
            )
            .AssertNoErrors();
    }

    /// <summary>The one media type of the stream, in the document the application serves.</summary>
    private static JsonElement ServedStream(string item)
    {
        var result = OpenApiGenerator.Run(Spec(item)).AssertNoErrors();

        return Stream(SpecFirstDocumentTests.PublishedDocumentFrom(result));
    }

    private static JsonElement Stream(JsonElement document) =>
        document
            .GetProperty("paths")
            .GetProperty("/docs/watch")
            .GetProperty("get")
            .GetProperty("responses")
            .GetProperty("200")
            .GetProperty("content")
            .GetProperty("text/event-stream");

    private static void AssertJson(string expected, JsonElement actual) =>
        Assert.Equal(
            JsonSerializer.Serialize(JsonDocument.Parse(expected).RootElement),
            JsonSerializer.Serialize(actual)
        );

    [VerifyTest]
    public void TheDocumentDescribesEachEventsNameAndData()
    {
        var stream = ServedStream(
            OneOf(Event("first", First), Event("again", First), Event("second", Second))
        );

        AssertJson(
            """
            {
              "oneOf": [
                {
                  "type": "object",
                  "properties": {
                    "event": { "type": "string", "const": "first" },
                    "data": {
                      "type": "string",
                      "contentMediaType": "application/json",
                      "contentSchema": { "$ref": "#/components/schemas/DocFirst" }
                    }
                  },
                  "required": ["event", "data"]
                },
                {
                  "type": "object",
                  "properties": {
                    "event": { "type": "string", "const": "again" },
                    "data": {
                      "type": "string",
                      "contentMediaType": "application/json",
                      "contentSchema": { "$ref": "#/components/schemas/DocFirst" }
                    }
                  },
                  "required": ["event", "data"]
                },
                {
                  "type": "object",
                  "properties": {
                    "event": { "type": "string", "const": "second" },
                    "data": {
                      "type": "string",
                      "contentMediaType": "application/json",
                      "contentSchema": { "$ref": "#/components/schemas/DocSecond" }
                    }
                  },
                  "required": ["event", "data"]
                }
              ]
            }
            """,
            stream.GetProperty("itemSchema")
        );
        Assert.Equal(
            stream.GetProperty("itemSchema").GetRawText(),
            stream.GetProperty("schema").GetProperty("items").GetRawText()
        );
    }

    /// <summary>
    /// The event type is written where it is used. A component of its name would take the name from
    /// the type a reader of the document generates.
    /// </summary>
    [VerifyTest]
    public void TheDocumentDeclaresTheDataAndNotTheEventType()
    {
        var document = SpecFirstDocumentTests.PublishedDocumentFrom(
            OpenApiGenerator.Run(Spec(OneOf(Event("first", First), Event("second", Second))))
        );

        Assert.Equal(
            ["DocFirst", "DocSecond"],
            document
                .GetProperty("components")
                .GetProperty("schemas")
                .EnumerateObject()
                .Select(schema => schema.Name)
        );
    }

    /// <summary>The conversion sends no <c>event</c> field, so the item does not promise one.</summary>
    [VerifyTest]
    public void AnEventWithNoNameIsDescribedByItsDataAlone()
    {
        AssertJson(
            """
            {
              "type": "object",
              "properties": {
                "data": {
                  "type": "string",
                  "contentMediaType": "application/json",
                  "contentSchema": { "$ref": "#/components/schemas/DocFirst" }
                }
              },
              "required": ["data"]
            }
            """,
            ServedStream(Event("first", First).Replace("const: first", ""))
                .GetProperty("itemSchema")
        );
    }

    /// <summary>A stream of payloads is still the event type's component, as a choice of them.</summary>
    [VerifyTest]
    public void AStreamOfPayloadsIsDescribedAsItWas()
    {
        var stream = ServedStream(OneOf(First, Second));

        Assert.Equal(
            "{\"$ref\":\"#/components/schemas/WatchEvent\"}",
            stream.GetProperty("itemSchema").GetRawText()
        );
    }

    /// <summary>
    /// The served document, read as a contract, generates the event type its own contract did.
    /// </summary>
    [VerifyTest]
    [Row("one", "{0}")]
    [Row("described", "{{ description: What happened., oneOf: [{0}, {1}] }}")]
    [Row("choice", "{{ oneOf: [{0}, {1}, {2}] }}")]
    [Row("unnamed", "{{ oneOf: [{0}, {3}] }}")]
    [Row("primitive", "{{ oneOf: [{0}, {4}] }}")]
    public void TheDocumentReadAsAContractGeneratesTheSameEventType(string _, string format)
    {
        var item = string.Format(
            format,
            Event("first", First),
            Event("'say \"hi\" \\ | , bye'", First),
            Event("second", Second),
            Event("unnamed", Second).Replace("const: unnamed", ""),
            Event("id", "{ $ref: '#/components/schemas/DocId' }")
        );

        var original = OpenApiGenerator.Run(Spec(item)).AssertNoErrors();
        var served = SpecFirstDocumentTests.PublishedDocumentFrom(original).GetRawText();
        var again = OpenApiGenerator.Run(served).AssertNoErrors();

        Assert.Equal(EventType(original), EventType(again));
        Assert.Equal(served, SpecFirstDocumentTests.PublishedDocumentFrom(again).GetRawText());
    }

    private static string EventType(GeneratorResult result)
    {
        var generated = result.SourceContaining("petstore.g.cs");
        var declared = generated.IndexOf("partial struct WatchEvent ", StringComparison.Ordinal);

        Assert.True(declared >= 0, "No WatchEvent in the generated source.");

        var line = generated.LastIndexOf('\n', declared) + 1;
        var indent = generated[line..].TakeWhile(char.IsWhiteSpace).Count();
        var end = "\n" + new string(' ', indent) + "}";

        return generated[line..generated.IndexOf(end, declared, StringComparison.Ordinal)];
    }
}
