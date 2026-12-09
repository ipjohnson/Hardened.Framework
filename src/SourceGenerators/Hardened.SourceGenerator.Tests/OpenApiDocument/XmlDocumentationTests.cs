using System.Linq;
using Hardened.SourceGenerator.OpenApiDocument;
using Hardened.Web.Runtime.Responses;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Hardened.SourceGenerator.Tests.OpenApiDocument;

/// <summary>
/// A handler's doc comment, read whether or not the host asked for structured trivia.
/// </summary>
/// <remarks>
/// <para>
/// The reader's own remarks used to say it read syntax rather than
/// <c>GetDocumentationCommentXml</c> so the document would not depend on whether a project emits an
/// XML file - and reading structured trivia has exactly that dependency. Roslyn only builds a
/// <c>DocumentationCommentTriviaSyntax</c> when the parse options ask it to; under
/// <c>DocumentationMode.None</c> a <c>///</c> line is ordinary comment trivia and there is nothing
/// structured to find.
/// </para>
/// <para>
/// So each case runs twice, under both parse modes. <c>None</c> is the one that was silently
/// producing nothing, and it is the mode a project gets by default.
/// </para>
/// </remarks>
public class XmlDocumentationTests
{
    private const string Source = """
        class C {
            /// <summary>Echoes a path token back.</summary>
            /// <remarks>Longer prose, <see cref="System.String"/> included.</remarks>
            /// <param name="id">The token to echo.</param>
            public string FromPath(string id) => id;
        }
        """;

    private static MethodDeclarationSyntax Method(DocumentationMode mode) =>
        CSharpSyntaxTree
            .ParseText(
                Source,
                new CSharpParseOptions(documentationMode: mode),
                cancellationToken: VerificationGlue.Tests.TestContext.Current!.CancellationToken
            )
            .GetRoot(VerificationGlue.Tests.TestContext.Current!.CancellationToken)
            .DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single();

    public static IEnumerable<DocumentationMode> Modes =>
        new List<DocumentationMode>() { DocumentationMode.Parse, DocumentationMode.None };

    [VerifyTest]
    [RowSource(nameof(Modes), DeterministicReplay = true)]
    public void TheSummaryIsRead(DocumentationMode mode) =>
        Assert.Equal("Echoes a path token back.", XmlDocumentation.Read(Method(mode)).Summary);

    /// <summary>
    /// The cref reads as the name it points at, where it stands. It used to be dropped under
    /// <c>None</c> and appended after the prose under <c>Parse</c>, so the same comment gave a
    /// different description depending on whether the project emitted an XML file.
    /// </summary>
    [VerifyTest]
    [RowSource(nameof(Modes), DeterministicReplay = true)]
    public void TheRemarksBecomeTheDescription(DocumentationMode mode) =>
        Assert.Equal(
            "Longer prose, String included.",
            XmlDocumentation.Read(Method(mode)).Description
        );

    [VerifyTest]
    [RowSource(nameof(Modes), DeterministicReplay = true)]
    public void AParamTagIsReadByName(DocumentationMode mode) =>
        Assert.Equal("The token to echo.", XmlDocumentation.ReadParameter(Method(mode), "id"));

    [VerifyTest]
    [RowSource(nameof(Modes), DeterministicReplay = true)]
    public void AParameterTheCommentDoesNotMentionReadsAsNothing(DocumentationMode mode) =>
        Assert.Null(XmlDocumentation.ReadParameter(Method(mode), "somethingElse"));

    [VerifyTest]
    [RowSource(nameof(Modes), DeterministicReplay = true)]
    public void AMemberWithNoCommentReadsAsNothing(
        DocumentationMode mode,
        CancellationToken cancellationToken
    )
    {
        var method = CSharpSyntaxTree
            .ParseText(
                "class C { public string M() => \"\"; }",
                new CSharpParseOptions(documentationMode: mode),
                cancellationToken: cancellationToken
            )
            .GetRoot(cancellationToken)
            .DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single();

        var (summary, description) = XmlDocumentation.Read(method);

        Assert.Null(summary);
        Assert.Null(description);
        Assert.Null(XmlDocumentation.ReadParameter(method, "id"));
    }

    private const string References = """
        class C {
            /// <summary>Reads <paramref name="id"/> as a <see cref="System.Collections.Generic.List{T}"/>.</summary>
            /// <remarks>Compared by <see cref="System.String.Equals(string, string)"/>, and never <see langword="null"/>.</remarks>
            public string Read(string id) => id;
        }
        """;

    private static MethodDeclarationSyntax Reference(DocumentationMode mode) =>
        CSharpSyntaxTree
            .ParseText(
                References,
                new CSharpParseOptions(documentationMode: mode),
                cancellationToken: VerificationGlue.Tests.TestContext.Current!.CancellationToken
            )
            .GetRoot(VerificationGlue.Tests.TestContext.Current!.CancellationToken)
            .DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single();

    /// <summary>
    /// A parameter reads as its name, a generic as C# writes it, a method without its parameter
    /// list, and a keyword as the keyword.
    /// </summary>
    [VerifyTest]
    [RowSource(nameof(Modes), DeterministicReplay = true)]
    public void EachKindOfReferenceReadsAsItsName(DocumentationMode mode)
    {
        var (summary, description) = XmlDocumentation.Read(Reference(mode));

        Assert.Equal("Reads id as a List<T>.", summary);
        Assert.Equal("Compared by Equals, and never null.", description);
    }

    private const string Entities = """
        class C {
            /// <summary>Created&lt;T&gt; carries the body &amp; the Location, &quot;both&quot;.</summary>
            /// <remarks>Copyright &#169; and &#x263A; are characters too; a stray & is prose.</remarks>
            public string Create() => "";
        }
        """;

    private static MethodDeclarationSyntax Entity(DocumentationMode mode) =>
        CSharpSyntaxTree
            .ParseText(
                Entities,
                new CSharpParseOptions(documentationMode: mode),
                cancellationToken: VerificationGlue.Tests.TestContext.Current!.CancellationToken
            )
            .GetRoot(VerificationGlue.Tests.TestContext.Current!.CancellationToken)
            .DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single();

    /// <summary>
    /// A doc comment has to write <c>&amp;lt;</c> to say <c>&lt;</c>, and the template's own
    /// exported document carried <c>Created&amp;lt;T&amp;gt;</c> through as text. Both paths decode.
    /// </summary>
    [VerifyTest]
    [RowSource(nameof(Modes), DeterministicReplay = true)]
    public void AnEntityIsTheCharacterItStandsFor(DocumentationMode mode) =>
        Assert.Equal(
            "Created<T> carries the body & the Location, \"both\".",
            XmlDocumentation.Read(Entity(mode)).Summary
        );

    [VerifyTest]
    [RowSource(nameof(Modes), DeterministicReplay = true)]
    public void ANumericEntityIsDecodedAndAStrayAmpersandIsKept(DocumentationMode mode) =>
        Assert.Equal(
            "Copyright \u00a9 and \u263a are characters too; a stray & is prose.",
            XmlDocumentation.Read(Entity(mode)).Description
        );
}
