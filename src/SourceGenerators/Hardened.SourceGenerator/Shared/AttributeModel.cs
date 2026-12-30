using CSharpAuthor;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Hardened.SourceGenerator.Shared;

public record AttributeModel(
    ITypeDefinition TypeDefinition,
    string Arguments,
    string PropertyAssignment
)
{
    /// <summary>
    /// The positional arguments whose value is a constant string, joined by the unit separator,
    /// so a diagnostic can read a value such as a query key without parsing
    /// <see cref="Arguments"/>. An argument that is not a constant is left out.
    /// </summary>
    /// <remarks>
    /// One string rather than a list, so the record's equality still compares values.
    /// </remarks>
    public string ConstantStrings { get; init; } = "";
}

public static class AttributeModelHelper
{
    public static IEnumerable<AttributeModel> GetAttributes(
        GeneratorSyntaxContext context,
        SyntaxList<AttributeListSyntax> attributeListSyntax,
        CancellationToken cancellationToken,
        Func<AttributeSyntax, bool>? filter = null
    ) =>
        GetAttributes(
            attributeListSyntax
                .SelectMany(list => list.Attributes)
                .Select(attribute => (attribute, context.SemanticModel)),
            cancellationToken,
            filter
        );

    /// <summary>
    /// The attributes <see cref="DeclaredAttributes"/> read, each bound by the model it came with.
    /// </summary>
    public static IEnumerable<AttributeModel> GetAttributes(
        IEnumerable<(AttributeSyntax Attribute, SemanticModel Model)> attributes,
        CancellationToken cancellationToken,
        Func<AttributeSyntax, bool>? filter = null
    )
    {
        foreach (var (attribute, model) in attributes)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!(filter?.Invoke(attribute) ?? true))
            {
                continue;
            }

            var operation = model.GetTypeInfo(attribute);

            if (operation.Type != null)
            {
                yield return InternalAttributeModel(model, attribute, operation);
            }
        }
    }

    public static AttributeModel? GetAttribute(
        GeneratorSyntaxContext context,
        AttributeSyntax attribute
    )
    {
        var operation = context.SemanticModel.GetTypeInfo(attribute);

        return operation.Type != null
            ? InternalAttributeModel(context.SemanticModel, attribute, operation)
            : null;
    }

    private static AttributeModel InternalAttributeModel(
        SemanticModel semanticModel,
        AttributeSyntax attribute,
        TypeInfo operation
    )
    {
        var arguments = "";
        var propertyAssignment = "";
        var constantStrings = new List<string>();

        if (attribute.ArgumentList != null)
        {
            var rewriter = new QualifyNamesRewriter(semanticModel);

            foreach (var attributeArgumentSyntax in attribute.ArgumentList.Arguments)
            {
                // NameEquals is "Property = value", NameColon is "parameter: value". Distinguishing
                // them syntactically rather than by looking for an "=" in the text is what keeps a
                // positional argument that merely contains one - a string "a=b", a comparison, a
                // lambda - from being emitted as a property initializer the attribute does not have.
                var value = rewriter.Rewrite(attributeArgumentSyntax.Expression);

                if (attributeArgumentSyntax.NameEquals != null)
                {
                    if (propertyAssignment.Length > 0)
                    {
                        propertyAssignment += ", ";
                    }

                    propertyAssignment += attributeArgumentSyntax.NameEquals.Name + " = " + value;
                }
                else
                {
                    if (
                        semanticModel.GetConstantValue(attributeArgumentSyntax.Expression) is
                        { HasValue: true, Value: string constant }
                    )
                    {
                        constantStrings.Add(constant);
                    }

                    if (arguments.Length > 0)
                    {
                        arguments += ", ";
                    }

                    arguments +=
                        attributeArgumentSyntax.NameColon != null
                            ? attributeArgumentSyntax.NameColon.Name + ": " + value
                            : value;
                }
            }
        }

        if (operation.Type == null)
        {
            throw new ArgumentNullException("operation.Type", "The type argument cannot be null.");
        }

        var type = operation.Type.GetTypeDefinition();

        if (!type.Name.EndsWith("Attribute"))
        {
            type = TypeDefinition.Get(type.Namespace, type.Name + "Attribute");
        }

        // A generic attribute keeps its arguments. Without this the type reduces to its simple
        // name, and the metadata array is emitted as `new TemplateAttribute()` for
        // `[Template<Views.Fortunes>]` - which does not compile, because the attribute is generic
        // and the arguments are not inferable from an object-initialised array.
        if (operation.Type is INamedTypeSymbol { IsGenericType: true } genericAttribute)
        {
            type = new GenericTypeDefinition(
                TypeDefinitionEnum.ClassDefinition,
                type.Namespace,
                type.Name,
                genericAttribute.TypeArguments.Select(GenericArgument).ToArray()
            );
        }

        return new AttributeModel(type, arguments, propertyAssignment)
        {
            ConstantStrings = string.Join("\u001f", constantStrings),
        };
    }

    /// <summary>
    /// A generic attribute's type argument, ready to re-emit.
    /// </summary>
    /// <remarks>
    /// An argument the semantic model cannot resolve - <c>[Output&lt;Views.Fortunes&gt;]</c>, where
    /// the view is another generator's output and generators see only the original compilation - is
    /// kept as written, in a <see cref="TypeParameterDefinition"/> so it stays relative. The symbol
    /// route would hand CSharpAuthor 2.0 an empty namespace, which Global mode now qualifies, and
    /// <c>global::Views.Fortunes</c> names nothing. The as-written name resolves in the generated
    /// file's own namespace, which sits beside the handler that declared it.
    /// </remarks>
    private static ITypeDefinition GenericArgument(ITypeSymbol argument) =>
        argument is IErrorTypeSymbol
            ? new TypeParameterDefinition(argument.ToDisplayString())
            : argument.GetTypeDefinition();

    /// <summary>
    /// Rewrites every name in an attribute argument to its <c>global::</c>-qualified form.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Attribute arguments are copied from the consumer's source into a generated file, and that
    /// file is written with <see cref="TypeOutputMode.Global"/> and carries none of the consumer's
    /// <c>using</c> directives. So the natural spelling of an enum argument -
    /// <c>[CacheControl(Type = CacheControlEnum.NoStore)]</c> under
    /// <c>using Hardened.Web.Runtime.CacheControl;</c> - emitted an unqualified name and failed
    /// with CS0103. The workaround was to write the enum fully qualified at every call site.
    /// </para>
    /// <para>
    /// Resolving through the semantic model rather than folding to a constant, because an enum's
    /// constant value is its underlying integer: <c>MaxAge | Public</c> would emit <c>33</c>, which
    /// needs a cast to assign back to the property and reads as nothing at all in generated output.
    /// </para>
    /// </remarks>
    private class QualifyNamesRewriter : CSharpSyntaxRewriter
    {
        private readonly SemanticModel _semanticModel;

        public QualifyNamesRewriter(SemanticModel semanticModel)
        {
            _semanticModel = semanticModel;
        }

        /// <summary>
        /// The argument as it should appear in generated source. Falls back to the original text if
        /// the visit produces nothing, so an expression this does not understand is copied through
        /// rather than dropped.
        /// </summary>
        public string Rewrite(ExpressionSyntax expression) =>
            Visit(expression)?.ToString() ?? expression.ToString();

        public override SyntaxNode? VisitMemberAccessExpression(
            MemberAccessExpressionSyntax node
        ) => Qualify(node) ?? base.VisitMemberAccessExpression(node);

        public override SyntaxNode? VisitQualifiedName(QualifiedNameSyntax node) =>
            Qualify(node) ?? base.VisitQualifiedName(node);

        public override SyntaxNode? VisitGenericName(GenericNameSyntax node) =>
            IsRightHandOfAName(node) ? node : Qualify(node) ?? base.VisitGenericName(node);

        public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node) =>
            IsRightHandOfAName(node) ? node : Qualify(node) ?? base.VisitIdentifierName(node);

        /// <summary>
        /// <c>nameof</c> evaluates to the source spelling of its argument, so qualifying inside it
        /// changes nothing and only makes the generated output harder to read.
        /// </summary>
        public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
        {
            if (
                node.Expression is IdentifierNameSyntax identifier
                && identifier.Identifier.ValueText == "nameof"
            )
            {
                return node;
            }

            return base.VisitInvocationExpression(node);
        }

        /// <summary>
        /// Whether this name is the trailing half of a larger one - the <c>B</c> of <c>A.B</c>.
        /// </summary>
        /// <remarks>
        /// It binds to the same symbol as the whole, so qualifying it in place would produce
        /// <c>A.global::A.B</c>. The enclosing node is what gets rewritten.
        /// </remarks>
        private static bool IsRightHandOfAName(SimpleNameSyntax node) =>
            (node.Parent is MemberAccessExpressionSyntax memberAccess && memberAccess.Name == node)
            || (node.Parent is QualifiedNameSyntax qualifiedName && qualifiedName.Right == node);

        private SyntaxNode? Qualify(ExpressionSyntax node)
        {
            var symbol = _semanticModel.GetSymbolInfo(node).Symbol;

            string? qualified = null;

            switch (symbol)
            {
                case ITypeSymbol type:
                    qualified = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    break;
                // Covers enum members and consts, both of which are static fields.
                case IFieldSymbol { IsStatic: true } field:
                    qualified = FullyQualifiedMember(field.ContainingType, field.Name);
                    break;
                case IPropertySymbol { IsStatic: true } property:
                    qualified = FullyQualifiedMember(property.ContainingType, property.Name);
                    break;
            }

            if (qualified == null)
            {
                return null;
            }

            // ParseTypeName for a type, ParseExpression for a member.
            //
            // They produce different syntax for the same text: "global::N.T" parses as a
            // QualifiedNameSyntax one way and a MemberAccessExpressionSyntax the other, and both
            // print identically, so the difference is invisible until something asks for the node's
            // type. VisitTypeOfExpression does - it casts the rewritten operand back to TypeSyntax -
            // and a MemberAccessExpressionSyntax there threw InvalidCastException out of the
            // rewriter and failed the whole generator, so any filter attribute carrying a typeof
            // argument took the build down with it. TypeSyntax derives from ExpressionSyntax, so a
            // type is still valid everywhere an expression was.
            ExpressionSyntax replacement =
                symbol is ITypeSymbol
                    ? SyntaxFactory.ParseTypeName(qualified)
                    : SyntaxFactory.ParseExpression(qualified);

            return replacement.WithTriviaFrom(node);
        }

        private static string? FullyQualifiedMember(
            INamedTypeSymbol? containingType,
            string name
        ) =>
            containingType == null
                ? null
                : containingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
                    + "."
                    + name;
    }
}
