using System.Text.Json;
using Hardened.IntegrationTests.Web.SUT;
using Hardened.IntegrationTests.WebApp.SUT.Controllers;
using Hardened.Requests.Runtime.Validation;

namespace Hardened.IntegrationTests.WebApp.SUT.Tests;

/// <summary>
/// A code-first enum's wire vocabulary, through the whole application.
/// </summary>
/// <remarks>
/// <para>
/// An enum reaches a client by three routes that share no code - a body written, a body read, and a
/// parameter bound from text - and is described to it by a fourth, the published document. They
/// have disagreed in every combination. Before this, the serializer wrote <c>{"priority":0}</c>
/// while the document declared <c>{"type":"string","enum":["InProgress"]}</c>, so a client
/// generated from the contract could not talk to the application that published it.
/// </para>
/// <para>
/// Held end to end rather than over the emitter, because that is the only level at which the four
/// are the same fact. Each is asserted against a literal, since the literal is what a client sends.
/// </para>
/// </remarks>
public class EnumVocabularyTests
{
    /// <summary>
    /// No attribute anywhere: the default an application gets for saying nothing.
    /// </summary>
    [VerifyTest]
    public async Task WriteUsesCamelCaseByDefault(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get("/enum-vocabulary/ticket");

        Assert.Equal(200, response.StatusCode);

        var body = await response.ReadTextAsync();

        Assert.Contains("\"priority\":\"inProgress\"", body);
        Assert.DoesNotContain("\"priority\":1", body);
    }

    /// <summary>
    /// Reading has to accept what writing produces, or the application refuses its own output.
    /// </summary>
    [VerifyTest]
    public async Task ReadAcceptsTheValueWriteProduces(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Post(
            new Ticket("Ship it", Priority.OnHold),
            "/enum-vocabulary/ticket"
        );

        Assert.Equal(200, response.StatusCode);
        Assert.Contains("onHold", await response.ReadTextAsync());
    }

    /// <summary>
    /// The harness reads a response with the resolvers the application writes it with, so a value
    /// the build wrote a converter for reads back as the enum. It threw on <c>"inProgress"</c>
    /// while the harness read with the web defaults alone.
    /// </summary>
    [VerifyTest]
    public async Task DeserializeReadsTheVocabularyBack(ITestWebApp testWebApp)
    {
        var ticket = (await testWebApp.Get("/enum-vocabulary/ticket")).Deserialize<Ticket>();
        var order = (await testWebApp.Get("/enum-vocabulary/order")).Deserialize<Order>();

        Assert.Equal(new Ticket("Ship it", Priority.InProgress), ticket);
        Assert.Equal(new Order(LegacyCode.AB12, Shipping.NextDay), order);
    }

    /// <summary>
    /// A dictionary keyed by the enum writes its keys in the vocabulary, and reads them back. It
    /// answered 500 with an empty body once the converter was registered, because the converter
    /// read and wrote values and System.Text.Json wants the property-name pair for a key.
    /// </summary>
    [VerifyTest]
    public async Task ADictionaryKeyIsWrittenInTheVocabulary(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get("/enum-vocabulary/by-priority/counts");

        Assert.Equal(200, response.StatusCode);

        var body = await response.ReadTextAsync();

        Assert.Contains("\"low\":1", body);
        Assert.Contains("\"inProgress\":2", body);
    }

    [VerifyTest]
    public async Task ADictionaryKeyIsReadInTheVocabulary(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Post(
            "{\"onHold\":3}",
            "/enum-vocabulary/by-priority/counts",
            request => request.Headers["Content-Type"] = "application/json"
        );

        Assert.Equal(200, response.StatusCode);
        Assert.Equal("3", await response.ReadTextAsync());
    }

    /// <summary>
    /// A value the application does not declare is refused rather than guessed at.
    /// </summary>
    [VerifyTest]
    public async Task ReadRefusesAnUndeclaredValue(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Post(
            "{\"title\":\"x\",\"priority\":\"urgent\"}",
            "/enum-vocabulary/ticket",
            request => request.Headers["Content-Type"] = "application/json"
        );

        Assert.Equal(400, response.StatusCode);
    }

    /// <summary>
    /// An undeclared body value is reported beside a path value that will not convert. The body
    /// used to be bound outside the binder's tries, so its failure replaced the path's.
    /// </summary>
    [VerifyTest]
    public async Task AnUndeclaredValueIsReportedBesideAPathFailure(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Put(
            "{\"title\":\"x\",\"priority\":\"urgent\"}",
            "/enum-vocabulary/ticket/abc",
            request => request.Headers["Content-Type"] = "application/json"
        );

        Assert.Equal(400, response.StatusCode);

        var error = response.Deserialize<RequestValidationError>();

        Assert.Equal(
            new[] { ("id", "invalid"), ("ticket.priority", "invalid") },
            error!.Errors.Select(e => (e.Field, e.Code))
        );
        Assert.Equal("'urgent' is not a value Priority declares.", error.Errors[1].Message);
    }

    /// <summary>
    /// The per-enum override, in both directions: one enum opting out of naming entirely and one
    /// choosing a vocabulary that is not a C# identifier at all.
    /// </summary>
    [VerifyTest]
    public async Task ADeclaredNamingOverridesTheDefault(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get("/enum-vocabulary/order");

        Assert.Equal(200, response.StatusCode);

        var body = await response.ReadTextAsync();

        Assert.Contains("\"code\":\"AB12\"", body);
        Assert.Contains("\"shipping\":\"next-day\"", body);
    }

    /// <summary>
    /// The route that never reaches a JSON converter.
    /// </summary>
    /// <remarks>
    /// A path or query value is text, so the binder converts it rather than the serializer - and
    /// without the same vocabulary registered there, an application accepts a value in a body and
    /// answers 400 to it in a query string. <c>next-day</c> is the case that cannot work by
    /// accident: it is not a valid C# identifier, so nothing reaches it through <c>Enum.Parse</c>.
    /// </remarks>
    [VerifyTest]
    public async Task AQueryParameterBindsTheSameVocabulary(ITestWebApp testWebApp)
    {
        var byDefault = await testWebApp.Get("/enum-vocabulary/by-priority?priority=inProgress");

        Assert.Equal(200, byDefault.StatusCode);
        Assert.Contains("InProgress", await byDefault.ReadTextAsync());

        var declared = await testWebApp.Get("/enum-vocabulary/by-shipping?shipping=next-day");

        Assert.Equal(200, declared.StatusCode);
        Assert.Contains("NextDay", await declared.ReadTextAsync());
    }

    /// <summary>
    /// The document declares exactly what the serializer writes.
    /// </summary>
    /// <remarks>
    /// The pairing this whole mechanism exists for. The document is the deliverable - consumers
    /// generate clients from it rather than reading the C# - so a vocabulary it does not share with
    /// the wire is a contract that cannot be honoured.
    /// </remarks>
    [VerifyTest]
    public async Task TheDocumentDeclaresTheValuesTheWireCarries(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get("/openapi.json");

        Assert.Equal(200, response.StatusCode);

        var schemas = JsonDocument
            .Parse(await response.ReadTextAsync())
            .RootElement.GetProperty("components")
            .GetProperty("schemas");

        Assert.Equal(
            new[] { "low", "inProgress", "onHold" },
            Values(schemas, "Ticket", "priority")
        );

        Assert.Equal(new[] { "AB12", "CD34" }, Values(schemas, "Order", "code"));
        Assert.Equal(new[] { "next-day", "two-day" }, Values(schemas, "Order", "shipping"));
    }

    /// <summary>
    /// An enum declared in a referenced library goes out as the string the document publishes.
    /// </summary>
    /// <remarks>
    /// The library declares no <c>[JsonEnumNaming]</c>. The enum got no converter for that reason,
    /// so the body carried <c>"shade":1</c> under a document declaring a string enum, and a client
    /// generated from the document failed to read the response.
    /// </remarks>
    [VerifyTest]
    public async Task AReferencedEnumIsWrittenAsTheDocumentPublishes(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get("/enum-vocabulary/paint");

        Assert.Equal(200, response.StatusCode);

        var body = await response.ReadTextAsync();

        Assert.Contains("\"shade\":\"darkGrey\"", body);

        var document = await testWebApp.Get("/openapi.json");
        var schemas = JsonDocument
            .Parse(await document.ReadTextAsync())
            .RootElement.GetProperty("components")
            .GetProperty("schemas");

        Assert.Equal(new[] { "light", "darkGrey" }, Values(schemas, "Paint", "shade"));
        Assert.Equal(
            new Paint("night", Shade.DarkGrey),
            (await testWebApp.Get("/enum-vocabulary/paint")).Deserialize<Paint>()
        );
    }

    /// <summary>
    /// A handler writing its own message names the declared value rather than the member.
    /// </summary>
    [VerifyTest]
    public void ToWireAnswersTheDeclaredValue()
    {
        Assert.Equal(
            "inProgress",
            Application.JsonEnums.PriorityWireConverter.ToWire(Priority.InProgress)
        );
        Assert.Equal(
            "next-day",
            Application.JsonEnums.ShippingWireConverter.ToWire(Shipping.NextDay)
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Application.JsonEnums.PriorityWireConverter.ToWire((Priority)9)
        );
    }

    /// <summary>
    /// Through the reference: an enum is one component, and the member refers to it, so a client
    /// generator produces one type per server enum rather than one per property.
    /// </summary>
    private static string[] Values(JsonElement schemas, string schema, string property)
    {
        var reference = schemas
            .GetProperty(schema)
            .GetProperty("properties")
            .GetProperty(property)
            .GetProperty("$ref")
            .GetString()!;

        return schemas
            .GetProperty(reference.Substring("#/components/schemas/".Length))
            .GetProperty("enum")
            .EnumerateArray()
            .Select(value => value.GetString()!)
            .ToArray();
    }
}
