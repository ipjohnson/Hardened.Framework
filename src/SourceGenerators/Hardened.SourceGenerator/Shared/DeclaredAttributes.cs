using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Hardened.SourceGenerator.Shared;

/// <summary>
/// The attributes written on a declaration, each with the <see cref="SemanticModel"/> that can bind
/// it.
/// </summary>
/// <remarks>
/// A semantic model covers one syntax tree and throws on a node of another. The attributes of a
/// <c>partial</c> class can be in any of its files, so <c>context.SemanticModel</c> is not enough to
/// read them with.
/// </remarks>
public static class DeclaredAttributes
{
    /// <summary>
    /// Every attribute of the class, from every declaration of it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Declarations are read in <see cref="InDeclarationOrder{T}"/>. Which one
    /// <paramref name="type"/> is does not matter, so every handler of the class reads the same
    /// list.
    /// </para>
    /// <para>
    /// An attribute on a base class is not read.
    /// </para>
    /// </remarks>
    public static IEnumerable<(AttributeSyntax Attribute, SemanticModel Model)> ClassAttributes(
        GeneratorSyntaxContext context,
        TypeDeclarationSyntax type
    ) =>
        Declarations(context, type)
            .SelectMany(declaration => On(context, declaration, declaration.AttributeLists));

    /// <summary>
    /// Every declaration of the class, in <see cref="InDeclarationOrder{T}"/>.
    /// </summary>
    public static IEnumerable<TypeDeclarationSyntax> Declarations(
        GeneratorSyntaxContext context,
        TypeDeclarationSyntax type
    )
    {
        var symbol = ModelFor(context, type).GetDeclaredSymbol(type);

        if (symbol == null || symbol.DeclaringSyntaxReferences.Length < 2)
        {
            return new[] { type };
        }

        return InDeclarationOrder(symbol.DeclaringSyntaxReferences, reference => reference)
            .Select(reference => reference.GetSyntax())
            .OfType<TypeDeclarationSyntax>();
    }

    /// <summary>
    /// The attributes in <paramref name="attributeLists"/>, which are written on
    /// <paramref name="declaration"/>.
    /// </summary>
    public static IEnumerable<(AttributeSyntax Attribute, SemanticModel Model)> On(
        GeneratorSyntaxContext context,
        SyntaxNode declaration,
        SyntaxList<AttributeListSyntax> attributeLists
    )
    {
        if (attributeLists.Count == 0)
        {
            yield break;
        }

        var model = ModelFor(context, declaration);

        foreach (var attributeList in attributeLists)
        {
            foreach (var attribute in attributeList.Attributes)
            {
                yield return (attribute, model);
            }
        }
    }

    /// <summary>
    /// Orders what is written on a class by file name, then by position in the file.
    /// </summary>
    /// <remarks>
    /// The file's name rather than its path, because a path differs between a developer's machine
    /// and CI. The path only separates two declarations at one position in two files of one name,
    /// where the directories they share do not affect the comparison.
    /// </remarks>
    public static IEnumerable<T> InDeclarationOrder<T>(
        IEnumerable<T> written,
        Func<T, SyntaxReference?> reference
    ) =>
        written
            .OrderBy(
                item => Path.GetFileName(reference(item)?.SyntaxTree.FilePath ?? ""),
                StringComparer.Ordinal
            )
            .ThenBy(item => reference(item)?.Span.Start ?? 0)
            .ThenBy(item => reference(item)?.SyntaxTree.FilePath ?? "", StringComparer.Ordinal);

    /// <summary>
    /// The semantic model that can bind <paramref name="node"/>, whichever file it is in.
    /// </summary>
    public static SemanticModel ModelFor(GeneratorSyntaxContext context, SyntaxNode node) =>
        node.SyntaxTree == context.SemanticModel.SyntaxTree
            ? context.SemanticModel
            : context.SemanticModel.Compilation.GetSemanticModel(node.SyntaxTree);
}
