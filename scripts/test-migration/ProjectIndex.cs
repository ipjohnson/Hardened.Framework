using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

// What the rewriter needs to know about the whole project, read from syntax alone.
sealed class ProjectIndex
{
    readonly Dictionary<string, string> constants = [];
    readonly Dictionary<string, bool> collections = [];
    readonly HashSet<(string Container, string Name)> hiddenNested = [];
    readonly HashSet<string> fileLocal = [];

    public HashSet<string> Classes { get; } = [];

    // Files that name ModuleTestAttribute other than as an attribute, as typeof(ModuleTestAttribute)
    // does. The rewriter turns every [ModuleTest] into [VerifyTest], so elsewhere the
    // DependencyModules.xUnit.Attributes using names nothing.
    public HashSet<string> NameModuleTest { get; } = [];

    public ProjectIndex(IEnumerable<SyntaxTree> trees)
    {
        var roots = trees.Select(t => t.GetRoot()).ToList();
        foreach (var node in roots.SelectMany(r => r.DescendantNodes()))
        {
            switch (node)
            {
                case ClassDeclarationSyntax c:
                    Classes.Add(c.Identifier.Text);
                    break;
                case IdentifierNameSyntax
                {
                    Identifier.Text: "ModuleTest" or "ModuleTestAttribute"
                } identifier
                    when identifier.FirstAncestorOrSelf<AttributeSyntax>() is null
                        && identifier.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null:
                    NameModuleTest.Add(node.SyntaxTree.FilePath);
                    break;
                case FieldDeclarationSyntax field when field.Modifiers.Any(SyntaxKind.ConstKeyword):
                    foreach (var variable in field.Declaration.Variables)
                    {
                        if (
                            variable.Initializer?.Value is LiteralExpressionSyntax literal
                            && literal.IsKind(SyntaxKind.StringLiteralExpression)
                        )
                        {
                            constants[$"{ContainerName(field)}.{variable.Identifier.Text}"] =
                                literal.Token.ValueText;
                        }
                    }
                    break;
            }
            if (
                node is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax
                && IsHidden((MemberDeclarationSyntax)node)
            )
            {
                var name = node is BaseTypeDeclarationSyntax t
                    ? t.Identifier.Text
                    : ((DelegateDeclarationSyntax)node).Identifier.Text;
                if (node.Parent is BaseTypeDeclarationSyntax parent)
                {
                    hiddenNested.Add((parent.Identifier.Text, name));
                }
                else
                {
                    fileLocal.Add(name);
                }
            }
        }

        // A [CollectionDefinition] with DisableParallelization becomes an exclusive group.
        foreach (
            var attribute in roots.SelectMany(r => r.DescendantNodes().OfType<AttributeSyntax>())
        )
        {
            if (
                Migration.Name(attribute) != "CollectionDefinition"
                || attribute.ArgumentList is not { } arguments
            )
            {
                continue;
            }
            collections[CollectionKey(arguments.Arguments[0].Expression)] = arguments.Arguments.Any(
                a =>
                    a.NameEquals?.Name.Identifier.Text == "DisableParallelization"
                    && a.Expression.ToString() == "true"
            );
        }
    }

    public bool IsExclusiveCollection(ExpressionSyntax name) =>
        collections.TryGetValue(CollectionKey(name), out var exclusive) && exclusive;

    // Whether a name in a typeof is a type the generated registration cannot see, because it or a
    // type it is nested in is private, protected, private protected or file-local. A simple name is
    // looked up in the types that enclose the attribute; a qualified one in the type it names.
    public bool IsHiddenType(SimpleNameSyntax name, SyntaxNode site)
    {
        var text = name.Identifier.Text;
        if (name.Parent is QualifiedNameSyntax qualified && qualified.Right == name)
        {
            return hiddenNested.Contains((LastIdentifier(qualified.Left), text));
        }
        return fileLocal.Contains(text)
            || site.Ancestors()
                .OfType<BaseTypeDeclarationSyntax>()
                .Any(t => hiddenNested.Contains((t.Identifier.Text, text)));
    }

    // A collection is named by a literal or a constant. The key is the string when it can be
    // resolved, so [Collection(Holder.Name)] finds [CollectionDefinition(Name)] declared in Holder.
    string CollectionKey(ExpressionSyntax expression)
    {
        var key = expression switch
        {
            LiteralExpressionSyntax literal => literal.Token.ValueText,
            IdentifierNameSyntax identifier => Constant(
                ContainerName(expression),
                identifier.Identifier.Text
            ),
            MemberAccessExpressionSyntax member => Constant(
                LastIdentifier(member.Expression),
                member.Name.Identifier.Text
            ),
            _ => null,
        };
        return key ?? expression.ToString();
    }

    string? Constant(string container, string name) =>
        constants.GetValueOrDefault($"{container}.{name}");

    static string ContainerName(SyntaxNode node) =>
        node.Ancestors().OfType<BaseTypeDeclarationSyntax>().FirstOrDefault()?.Identifier.Text
        ?? "";

    static string LastIdentifier(SyntaxNode node) =>
        node switch
        {
            QualifiedNameSyntax q => q.Right.Identifier.Text,
            MemberAccessExpressionSyntax m => m.Name.Identifier.Text,
            SimpleNameSyntax s => s.Identifier.Text,
            AliasQualifiedNameSyntax a => a.Name.Identifier.Text,
            _ => node.ToString(),
        };

    static bool IsHidden(MemberDeclarationSyntax declaration)
    {
        for (
            SyntaxNode? node = declaration;
            node is MemberDeclarationSyntax member;
            node = node.Parent
        )
        {
            if (member is not (BaseTypeDeclarationSyntax or DelegateDeclarationSyntax))
            {
                break;
            }
            var modifiers = member.Modifiers;
            if (modifiers.Any(SyntaxKind.FileKeyword))
            {
                return true;
            }
            var nested = node.Parent is BaseTypeDeclarationSyntax;
            if (
                nested
                && !modifiers.Any(SyntaxKind.PublicKeyword)
                && !modifiers.Any(SyntaxKind.InternalKeyword)
            )
            {
                return true;
            }
        }
        return false;
    }
}
