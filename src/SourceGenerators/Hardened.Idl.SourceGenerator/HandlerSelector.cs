using System.Collections.Generic;
using CSharpAuthor;
using Hardened.Generation.Models;
using Hardened.SourceGenerator.Requests;
using Hardened.SourceGenerator.Shared;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Hardened.Idl.SourceGenerator;

internal static class HandlerSelector
{
    private const string HandlerAttributeName = "Handler";

    public static bool Predicate(SyntaxNode node, CancellationToken cancellationToken)
    {
        return node is ClassDeclarationSyntax && node.IsAttributed(HandlerAttributeName);
    }

    public static HandlerInfo? Transform(
        GeneratorSyntaxContext context,
        CancellationToken cancellationToken
    )
    {
        var classDeclaration = (ClassDeclarationSyntax)context.Node;

        // Get class type from syntax (no semantic model needed)
        var implementationType = classDeclaration.GetTypeDefinition();

        // Every entry in the base list, not the first one.
        //
        // This used to take BaseList.Types.FirstOrDefault() and call it "the interface the class
        // implements". C# requires a base class to come first, so
        //
        //     class CatalogHandler : HandlerBase, ICatalogService
        //
        // registered HandlerBase and left ICatalogService unimplemented by anything - a clean build
        // with no diagnostic and every route on that service dead at request time. Which entry is
        // the service interface cannot be decided here, because the interface is generated and the
        // semantic model in this pass may not have it yet. So all of them are carried and the
        // routing table, which knows what the description declared, picks.
        var candidates = new List<ITypeDefinition>();
        var declarations = Declarations(context, classDeclaration);

        foreach (var declaration in declarations)
        {
            if (declaration.BaseList == null)
            {
                continue;
            }

            foreach (var baseType in declaration.BaseList.Types)
            {
                var resolved = baseType.Type.GetTypeDefinition(
                    DeclaredAttributes.ModelFor(context, baseType)
                );

                if (resolved == null)
                {
                    // If semantic model can't resolve it (generated type), extract from syntax
                    var baseTypeName = baseType.Type.ToString();
                    var classNs = declaration.GetNamespace();
                    resolved = TypeDefinition.Get(classNs, baseTypeName);
                }

                // Two declarations may name one interface.
                if (!candidates.Contains(resolved))
                {
                    candidates.Add(resolved);
                }
            }
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        // Collect class-level attributes (excluding Handler)
        var classFilters = AttributeModelHelper
            .GetAttributes(
                DeclaredAttributes.ClassAttributes(context, classDeclaration),
                cancellationToken,
                attr =>
                {
                    var name = attr.Name.ToString();
                    return !name.Equals(HandlerAttributeName)
                        && !name.Equals(HandlerAttributeName + "Attribute");
                }
            )
            .ToList();

        // Collect method-level attributes
        var methodFilters = new List<HandlerMethodFilterInfo>();
        foreach (var parts in Methods(context, declarations, cancellationToken))
        {
            var methodAttrs = AttributeModelHelper
                .GetAttributes(
                    parts.SelectMany(part =>
                        DeclaredAttributes.On(context, part, part.AttributeLists)
                    ),
                    cancellationToken
                )
                .ToList();

            var outputType = parts
                .Select(part => OutputAttributeSelector.Read(context, part))
                .FirstOrDefault(output => output != null);

            // The same reading the attribute-routed path makes on its own handler method, over the
            // method, its class and the assembly. A described operation's guards can only be
            // written here, so this is the only place they can be read from.
            var declared = FilterResponseSelector.Read(context, parts, cancellationToken);

            if (methodAttrs.Count > 0 || outputType != null || !declared.IsEmpty)
            {
                methodFilters.Add(
                    new HandlerMethodFilterInfo(
                        parts[0].Identifier.Text,
                        methodAttrs,
                        outputType,
                        declared
                    )
                );
            }
        }

        return new HandlerInfo(
            implementationType,
            candidates,
            classFilters,
            methodFilters,
            LocationOf(classDeclaration)
        );
    }

    /// <summary>
    /// Every declaration of the class, the one carrying <c>[Handler]</c> first.
    /// </summary>
    /// <remarks>
    /// First because order decides twice: <see cref="HandlerInfo.ServiceInterface"/> takes the
    /// first base type that names a described service, and <see cref="RequestModelBuilder"/> takes
    /// the first method that has the operation's name. An overload in a file whose name sorts
    /// earlier would otherwise replace the handler's method and drop the guard on it.
    /// </remarks>
    private static List<ClassDeclarationSyntax> Declarations(
        GeneratorSyntaxContext context,
        ClassDeclarationSyntax handler
    ) =>
        DeclaredAttributes
            .Declarations(context, handler)
            .OfType<ClassDeclarationSyntax>()
            .OrderBy(declaration => declaration == handler ? 0 : 1)
            .ToList();

    /// <summary>
    /// The class's methods, each with every declaration of it. A <c>partial</c> method has two.
    /// </summary>
    private static IEnumerable<IReadOnlyList<MethodDeclarationSyntax>> Methods(
        GeneratorSyntaxContext context,
        IReadOnlyList<ClassDeclarationSyntax> declarations,
        CancellationToken cancellationToken
    ) =>
        declarations
            .SelectMany(declaration => declaration.Members.OfType<MethodDeclarationSyntax>())
            .GroupBy(
                method =>
                {
                    var symbol = DeclaredAttributes
                        .ModelFor(context, method)
                        .GetDeclaredSymbol(method, cancellationToken);

                    return symbol?.PartialDefinitionPart ?? symbol;
                },
                SymbolEqualityComparer.Default
            )
            .Select(parts => parts.ToList());

    /// <summary>
    /// The class name's own span, so a diagnostic underlines the handler rather than its whole body.
    /// </summary>
    private static Location LocationOf(ClassDeclarationSyntax classDeclaration) =>
        classDeclaration.Identifier.GetLocation();
}
