using System.Text.Json;
using Hardened.Requests.Abstract.Errors;
using Hardened.Requests.Runtime.Errors;
using Hardened.SourceGeneration.Testing;
using Hardened.SourceGenerator.OpenApiDocument;
using Hardened.Web.Runtime.Attributes;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Hardened.Web.SourceGenerator.Tests;

/// <summary>
/// What the document publishes at a status a replacement <c>IExceptionToModelConverter</c>
/// declares with <c>[ConvertsTo&lt;T&gt;]</c>.
/// </summary>
public class ConvertedBodyDocumentTests
{
    private static readonly Type[] Anchors =
    [
        typeof(GetAttribute),
        typeof(ConvertsToAttribute<>),
        typeof(ExceptionToModelConverter),
    ];

    private const string ProblemRecord = """
        public record ValidationProblem(
            string Type,
            string Title,
            int Status,
            string? Detail,
            IReadOnlyList<RequestValidationFieldError> Errors
        ) : IProblemDetails;
        """;

    private const string PlainRecord = """
        public record ValidationProblem(
            string Title,
            int Status,
            IReadOnlyList<RequestValidationFieldError> Errors
        );
        """;

    private const string Controller = """
        public class TodoController
        {
            [Get("/todos/{id}")]
            public string ById(int id) => "";

            [Get("/slow")]
            [Timeout(Milliseconds = 1000)]
            public string Slow() => "";
        }
        """;

    private static GeneratorResult Run(string declarations, string model = ProblemRecord) =>
        GeneratorTestHarness.Run(
            new Dictionary<string, string>
            {
                ["Test.cs"] = $$"""
                using System;
                using System.Collections.Generic;
                using Hardened.Requests.Abstract.Errors;
                using Hardened.Requests.Abstract.Execution;
                using Hardened.Requests.Abstract.Responses;
                using Hardened.Requests.Runtime.Filters;
                using Hardened.Requests.Runtime.Validation;
                using Hardened.Shared.Runtime.Attributes;
                using Hardened.Web.Runtime.Attributes;

                namespace TestApp;

                [HardenedModule]
                {{GeneratedOpenApiDocument.EnableAttribute}}
                public partial class TestApplication { }

                {{model}}

                public record GatewayProblem(string Code);

                {{declarations}}
                public class ValidationProblemConverter : IExceptionToModelConverter
                {
                    public (int, object) ConvertExceptionToModel(
                        IExecutionContext context,
                        Exception exp
                    ) => (500, new object());
                }

                {{Controller}}
                """,
            },
            new[] { new WebLibrarySourceGenerator() },
            Anchors
        );

    private static JsonElement Document(GeneratorResult result) =>
        JsonDocument
            .Parse(GeneratedOpenApiDocument.Extract(result.SourceContaining("OpenApiDocument")))
            .RootElement.Clone();

    private static JsonElement Response(JsonElement document, string path, string status) =>
        document
            .GetProperty("paths")
            .GetProperty(path)
            .GetProperty("get")
            .GetProperty("responses")
            .GetProperty(status);

    private static string[] MediaTypes(JsonElement response) =>
        response.GetProperty("content").EnumerateObject().Select(entry => entry.Name).ToArray();

    private static string? Reference(JsonElement response, string mediaType) =>
        response
            .GetProperty("content")
            .GetProperty(mediaType)
            .GetProperty("schema")
            .GetProperty("$ref")
            .GetString();

    private static string[] Components(JsonElement document) =>
        document
            .GetProperty("components")
            .GetProperty("schemas")
            .EnumerateObject()
            .Select(entry => entry.Name)
            .ToArray();

    [VerifyTest]
    public void TheValidationFourHundredDescribesTheDeclaredProblemBody()
    {
        var document = Document(Run("[ConvertsTo<ValidationProblem>(400)]").AssertNoErrors());

        var response = Response(document, "/todos/{id}", "400");

        Assert.Equal(["application/problem+json"], MediaTypes(response));
        Assert.Equal(
            "#/components/schemas/ValidationProblem",
            Reference(response, "application/problem+json")
        );
        Assert.Contains("ValidationProblem", Components(document));
        Assert.DoesNotContain("RequestValidationError", Components(document));
    }

    [VerifyTest]
    public void ABodyThatIsNotAProblemIsPublishedAsJson()
    {
        var document = Document(
            Run("[ConvertsTo<ValidationProblem>(400)]", PlainRecord).AssertNoErrors()
        );

        Assert.Equal(["application/json"], MediaTypes(Response(document, "/todos/{id}", "400")));
    }

    [VerifyTest]
    public void ADeclaredContentTypeIsPublished()
    {
        var document = Document(
            Run(
                    "[ConvertsTo<ValidationProblem>(400, ContentType = \"application/problem+json\")]",
                    PlainRecord
                )
                .AssertNoErrors()
        );

        Assert.Equal(
            ["application/problem+json"],
            MediaTypes(Response(document, "/todos/{id}", "400"))
        );
    }

    [VerifyTest]
    public void WithoutADeclarationTheFrameworkEnvelopeIsPublished()
    {
        var document = Document(Run("").AssertNoErrors());

        Assert.Equal(
            "#/components/schemas/RequestValidationError",
            Reference(Response(document, "/todos/{id}", "400"), "application/problem+json")
        );
    }

    /// <summary>
    /// A filter's <c>[AnswersStatus]</c> refusal reaches the wire through the converter as well,
    /// so its declared <c>ErrorModel</c> is replaced at a declared status and kept at any other.
    /// </summary>
    [VerifyTest]
    public void AFiltersRefusalAtADeclaredStatusDescribesTheDeclaredBody()
    {
        var document = Document(
            Run("[ConvertsTo<ValidationProblem>(400)]\n[ConvertsTo<GatewayProblem>(504)]")
                .AssertNoErrors()
        );

        var timeout = Response(document, "/slow", "504");

        Assert.Equal(["application/json"], MediaTypes(timeout));
        Assert.Equal("#/components/schemas/GatewayProblem", Reference(timeout, "application/json"));
        Assert.Equal(
            "The operation did not finish inside its budget.",
            timeout.GetProperty("description").GetString()
        );
    }

    [VerifyTest]
    public void AStatusNoDeclarationNamesKeepsTheFrameworkEnvelope()
    {
        var document = Document(Run("[ConvertsTo<ValidationProblem>(400)]").AssertNoErrors());

        Assert.Equal(
            "#/components/schemas/ErrorModel",
            Reference(Response(document, "/slow", "504"), "application/problem+json")
        );
    }

    [VerifyTest]
    public void ADeclarationOnAClassThatIsNotAConverterIsAnError()
    {
        var result = Run(
            """
            [ConvertsTo<ValidationProblem>(400)]
            public class NotAConverter { }

            """
        );

        var reported = result.GeneratorDiagnostics.Single(diagnostic =>
            diagnostic.Id == OpenApiDocumentDiagnostics.ConvertsToUnreadId
        );

        Assert.Equal(DiagnosticSeverity.Error, reported.Severity);
        Assert.Contains("TestApp.NotAConverter", reported.GetMessage());
    }

    [VerifyTest]
    public void AContentTypeThatIsNotJsonIsAnError()
    {
        var result = Run("[ConvertsTo<ValidationProblem>(400, ContentType = \"text/plain\")]");

        var reported = result.GeneratorDiagnostics.Single(diagnostic =>
            diagnostic.Id == OpenApiDocumentDiagnostics.ConvertsToUnreadId
        );

        Assert.Contains("'text/plain'", reported.GetMessage());
        Assert.Equal(
            "#/components/schemas/RequestValidationError",
            Reference(Response(Document(result), "/todos/{id}", "400"), "application/problem+json")
        );
    }

    [VerifyTest]
    public void TwoDeclarationsOfOneStatusAreAnErrorAndNeitherIsPublished()
    {
        var result = Run("[ConvertsTo<ValidationProblem>(400)]\n[ConvertsTo<GatewayProblem>(400)]");

        var reported = result.GeneratorDiagnostics.Single(diagnostic =>
            diagnostic.Id == OpenApiDocumentDiagnostics.ConvertsToConflictId
        );

        Assert.Equal(DiagnosticSeverity.Error, reported.Severity);
        Assert.Contains("Status 400", reported.GetMessage());
        Assert.Contains("ConvertsTo<TestApp.ValidationProblem>(400)", reported.GetMessage());
        Assert.Contains("ConvertsTo<TestApp.GatewayProblem>(400)", reported.GetMessage());
        Assert.Equal(
            "#/components/schemas/RequestValidationError",
            Reference(Response(Document(result), "/todos/{id}", "400"), "application/problem+json")
        );
    }
}
