using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hardened.Requests.Abstract.Attributes;
using Hardened.Requests.Runtime.Validation;
using Hardened.Shared.Runtime.Attributes;
using Hardened.SourceGeneration.Testing;
using Hardened.Web.Runtime.Attributes;
using Hardened.Web.Runtime.OpenApi;
using Microsoft.CodeAnalysis;
using ValidationModules;
using Xunit;

namespace Hardened.Web.SourceGenerator.Tests;

/// <summary>
/// The document half of a constraint on a hand-written handler's parameter: the same attribute
/// the parameters validator enforces is published as the facet it declares.
/// </summary>
/// <remarks>
/// In this project rather than beside the other document tests because the constraint vocabulary
/// has to resolve, and this is the test project that references it.
/// </remarks>
public class ParameterConstraintDocumentTests
{
    private static readonly Type[] Anchors =
    [
        typeof(GetAttribute), // Hardened.Web.Runtime
        typeof(FromBodyAttribute), // Hardened.Requests.Abstract
        typeof(ValidationFilterProvider<object>), // Hardened.Requests.Runtime
        typeof(IValidatorFor<object>), // ValidationModules.Runtime
        typeof(EnableAttribute<>), // Hardened.Shared.Runtime
        typeof(OpenApiDocumentPublishing), // the marker
    ];

    private const string Source = """
        using System.Text.RegularExpressions;
        using Hardened.Shared.Runtime.Attributes;
        using Hardened.Web.Runtime.Attributes;
        using Hardened.Web.Runtime.OpenApi;
        using ValidationModules.Constraints;

        namespace TestApp;

        [HardenedModule]
        [Enable<OpenApiDocumentPublishing>]
        public partial class Application { }

        public class RateController {
            [Get("/rates/{count:int}")]
            public string Read(
                [Range(Min = 1, Max = 100)] int count,
                [FromQueryString] [Range(Min = 2, Max = 8)] int precision,
                [FromHeader("X-Region")] [Required] [StringLength(2, Min = 2)] string region,
                [FromHeader("X-Code")] [StringLength(8)] string code,
                [FromQueryString] [Required] [Pattern("^[a-z]+$")] string? tag,
                [FromQueryString] [Required(AllowEmptyStrings = true)] string? label,
                [FromQueryString] [Required] int? page,
                [FromQueryString] [Pattern(typeof(RatePatterns), nameof(RatePatterns.Sku))] string? sku,
                [FromQueryString] [Pattern(typeof(RatePatterns), nameof(RatePatterns.Zone))] string? zone,
                [FromQueryString] [Pattern(typeof(RatePatterns), nameof(RatePatterns.Folded))] string? folded,
                [FromQueryString] [Pattern(typeof(RatePatterns), nameof(RatePatterns.Built))] string? built,
                [FromQueryString] [Pattern("^[a-z]+$", Options = RegexOptions.IgnoreCase)] string? word) => region;
        }

        // Bodied rather than partial: the harness does not run the regex generator.
        public static class RatePatterns {
            [GeneratedRegex("^[A-Z]{3}-\\d+$", RegexOptions.None, matchTimeoutMilliseconds: 50)]
            public static Regex Sku() => new("^[A-Z]{3}-\\d+$");

            [GeneratedRegex("^[a-z]{2}$")]
            public static Regex Zone => new("^[a-z]{2}$");

            [GeneratedRegex("^[a-z]+$", RegexOptions.IgnoreCase)]
            public static Regex Folded() => new("^[a-z]+$", RegexOptions.IgnoreCase);

            public static Regex Built() => new("^[0-9]+$");
        }
        """;

    private static JsonElement Document()
    {
        var result = GeneratorTestHarness
            .Run(
                new Dictionary<string, string> { ["Test.cs"] = Source },
                new IIncrementalGenerator[]
                {
                    new WebLibrarySourceGenerator(),
                    ValidationModulesPackage.Generator(),
                },
                Anchors,
                buildProperties: ValidationModulesPackage.BuildProperties
            )
            .AssertNoErrors();

        var match = Regex.Match(
            result.SourceContaining("OpenApiDocument"),
            @"new byte\[\]\s*\{(.*?)\}\s*;",
            RegexOptions.Singleline
        );

        Assert.True(match.Success, "No document byte array in the generated source.");

        var bytes = match
            .Groups[1]
            .Value.Split(
                ',',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
            )
            .Select(byte.Parse)
            .ToArray();

        using var source = new MemoryStream(bytes, writable: false);
        using var gzip = new GZipStream(source, CompressionMode.Decompress);
        using var inflated = new MemoryStream();

        gzip.CopyTo(inflated);

        return JsonDocument.Parse(inflated.ToArray()).RootElement.Clone();
    }

    private static JsonElement Parameter(JsonElement document, string name)
    {
        var operation = document
            .GetProperty("paths")
            .GetProperty("/rates/{count}")
            .GetProperty("get");

        foreach (var parameter in operation.GetProperty("parameters").EnumerateArray())
        {
            if (parameter.GetProperty("name").GetString() == name)
            {
                return parameter;
            }
        }

        throw new Xunit.Sdk.XunitException(
            $"No parameter named '{name}'. The operation was: {operation.GetRawText()}"
        );
    }

    [VerifyTest]
    public void ABoundOnAPathTokenIsPublishedAsMinimumAndMaximum()
    {
        var schema = Parameter(Document(), "count").GetProperty("schema");

        Assert.Equal("integer", schema.GetProperty("type").GetString());
        Assert.Equal(1, schema.GetProperty("minimum").GetInt32());
        Assert.Equal(100, schema.GetProperty("maximum").GetInt32());
    }

    [VerifyTest]
    public void ABoundOnAQueryValueIsPublishedAsMinimumAndMaximum()
    {
        var schema = Parameter(Document(), "precision").GetProperty("schema");

        Assert.Equal(2, schema.GetProperty("minimum").GetInt32());
        Assert.Equal(8, schema.GetProperty("maximum").GetInt32());
    }

    [VerifyTest]
    public void ALengthOnAHeaderIsPublishedAsMinLengthAndMaxLength()
    {
        var schema = Parameter(Document(), "X-Region").GetProperty("schema");

        Assert.Equal("string", schema.GetProperty("type").GetString());
        Assert.Equal(2, schema.GetProperty("minLength").GetInt32());
        Assert.Equal(2, schema.GetProperty("maxLength").GetInt32());
    }

    /// <summary>
    /// ValidationModules 1.2 reads one argument as the maximum, so the document has to as well.
    /// Reading only the two-argument form left <c>maxLength</c> out.
    /// </summary>
    [VerifyTest]
    public void ALengthWithOnlyAMaximumIsPublishedAsMaxLength()
    {
        var schema = Parameter(Document(), "X-Code").GetProperty("schema");

        Assert.Equal(8, schema.GetProperty("maxLength").GetInt32());
        Assert.False(schema.TryGetProperty("minLength", out _));
    }

    /// <summary>
    /// A nullable parameter is optional by its type, and <c>[Required]</c> is what says the caller
    /// must send it anyway - so the document says so too, beside the pattern.
    /// </summary>
    [VerifyTest]
    public void ARequiredNullableQueryValueIsPublishedAsRequiredWithItsPattern()
    {
        var parameter = Parameter(Document(), "tag");

        Assert.True(parameter.GetProperty("required").GetBoolean());
        Assert.Equal(
            "^[a-z]+$",
            parameter.GetProperty("schema").GetProperty("pattern").GetString()
        );
    }

    /// <summary>
    /// <c>[Required]</c> refuses an empty string, and <c>required</c> only says the value is sent.
    /// </summary>
    [VerifyTest]
    public void ARequiredStringIsPublishedWithMinLengthOne()
    {
        var schema = Parameter(Document(), "tag").GetProperty("schema");

        Assert.Equal(1, schema.GetProperty("minLength").GetInt32());
    }

    [VerifyTest]
    public void ARequiredStringThatAllowsEmptyIsPublishedWithoutMinLength()
    {
        var schema = Parameter(Document(), "label").GetProperty("schema");

        Assert.False(schema.TryGetProperty("minLength", out _));
    }

    [VerifyTest]
    public void ARequiredStringKeepsTheMinLengthItsLengthDeclares()
    {
        var schema = Parameter(Document(), "X-Region").GetProperty("schema");

        Assert.Equal(2, schema.GetProperty("minLength").GetInt32());
        Assert.Single(Regex.Matches(schema.GetRawText(), "minLength"));
    }

    /// <summary>
    /// The reference form's expression is in the <c>[GeneratedRegex]</c> on the member it names,
    /// and a client validating from the document refuses only what that expression refuses.
    /// </summary>
    [VerifyTest]
    public void AGeneratedRegexMethodIsPublishedAsThePattern()
    {
        var schema = Parameter(Document(), "sku").GetProperty("schema");

        Assert.Equal(@"^[A-Z]{3}-\d+$", schema.GetProperty("pattern").GetString());
    }

    [VerifyTest]
    public void AGeneratedRegexPropertyIsPublishedAsThePattern()
    {
        var schema = Parameter(Document(), "zone").GetProperty("schema");

        Assert.Equal("^[a-z]{2}$", schema.GetProperty("pattern").GetString());
    }

    /// <summary>
    /// <c>pattern</c> has no flags, so a case-insensitive expression published as written would
    /// refuse values the server accepts.
    /// </summary>
    [VerifyTest]
    public void AGeneratedRegexIgnoringCaseIsNotPublished()
    {
        var schema = Parameter(Document(), "folded").GetProperty("schema");

        Assert.False(schema.TryGetProperty("pattern", out _));
    }

    [VerifyTest]
    public void AnInlinePatternIgnoringCaseIsNotPublished()
    {
        var schema = Parameter(Document(), "word").GetProperty("schema");

        Assert.False(schema.TryGetProperty("pattern", out _));
    }

    /// <summary>
    /// A member without <c>[GeneratedRegex]</c> builds its expression at run time, so the
    /// generator has nothing to publish.
    /// </summary>
    [VerifyTest]
    public void AMemberWithoutGeneratedRegexIsNotPublished()
    {
        var schema = Parameter(Document(), "built").GetProperty("schema");

        Assert.False(schema.TryGetProperty("pattern", out _));
    }

    [VerifyTest]
    public void ARequiredNumberIsPublishedWithoutMinLength()
    {
        var schema = Parameter(Document(), "page").GetProperty("schema");

        Assert.False(schema.TryGetProperty("minLength", out _));
    }
}
