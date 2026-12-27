using System.Collections.Generic;
using System.Linq;
using Hardened.SourceGenerator.Models.Request;
using Hardened.SourceGenerator.OpenApiDocument;
using Hardened.SourceGenerator.Requests;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Hardened.SourceGenerator.Shared;

/// <summary>
/// The bodies a replacement <c>IExceptionToModelConverter</c> declares with
/// <c>[ConvertsTo&lt;T&gt;]</c>, read for the document.
/// </summary>
public static partial class EntryPointSelector
{
    private const string ConvertsToMetadataName =
        "Hardened.Requests.Abstract.Errors.ConvertsToAttribute`1";

    private const string ConverterMetadataName =
        "Hardened.Requests.Abstract.Errors.IExceptionToModelConverter";

    private const string ConvertsToName = "ConvertsTo";

    private const string JsonMediaType = "application/json";

    private const string ProblemJsonMediaType = "application/problem+json";

    static partial void ReadConvertedBodies(
        GeneratorSyntaxContext context,
        Model model,
        CancellationToken cancellationToken
    )
    {
        var compilation = context.SemanticModel.Compilation;
        var attribute = compilation.GetTypeByMetadataName(ConvertsToMetadataName);

        if (attribute == null)
        {
            return;
        }

        var names = CandidateNames(compilation, cancellationToken);

        if (names.Count == 0)
        {
            return;
        }

        var converter = compilation.GetTypeByMetadataName(ConverterMetadataName);
        var declared = new SortedDictionary<int, List<(string Name, ResponseSchemaModel Body)>>();
        var unread = new List<string>();

        var candidates = compilation
            .GetSymbolsWithName(names.Contains, SymbolFilter.Type, cancellationToken)
            .OfType<INamedTypeSymbol>()
            .OrderBy(type => type.ToDisplayString(), StringComparer.Ordinal);

        foreach (var type in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var declarations = type.GetAttributes()
                .Where(data =>
                    SymbolEqualityComparer.Default.Equals(
                        data.AttributeClass?.OriginalDefinition,
                        attribute
                    )
                )
                .ToList();

            if (declarations.Count == 0)
            {
                continue;
            }

            var className = type.ToDisplayString();

            if (
                converter == null
                || !type.AllInterfaces.Contains(converter, SymbolEqualityComparer.Default)
            )
            {
                unread.Add(
                    $"[ConvertsTo] on {className}, which does not implement IExceptionToModelConverter"
                );

                continue;
            }

            foreach (var declaration in declarations)
            {
                if (
                    declaration.AttributeClass?.TypeArguments.FirstOrDefault() is not { } body
                    || declaration.ConstructorArguments.FirstOrDefault().Value is not int status
                )
                {
                    continue;
                }

                var label = $"[ConvertsTo<{body.ToDisplayString()}>({status})] on {className}";
                var contentType =
                    declaration
                        .NamedArguments.FirstOrDefault(argument => argument.Key == "ContentType")
                        .Value.Value as string;

                bool isProblem;

                if (contentType == null)
                {
                    isProblem = ProblemBodies.Implement(body);
                }
                else if (IsMediaType(contentType, ProblemJsonMediaType))
                {
                    isProblem = true;
                }
                else if (IsMediaType(contentType, JsonMediaType))
                {
                    isProblem = false;
                }
                else
                {
                    unread.Add(
                        $"{label}, whose ContentType '{contentType}' is neither {JsonMediaType} nor {ProblemJsonMediaType}"
                    );

                    continue;
                }

                if (status < 400)
                {
                    unread.Add($"{label}, whose status is not a failure");

                    continue;
                }

                if (JsonSchemaWriter.Write(body, compilation.Assembly) is not { } schema)
                {
                    continue;
                }

                if (!declared.TryGetValue(status, out var atStatus))
                {
                    declared[status] = atStatus = new List<(string, ResponseSchemaModel)>();
                }

                atStatus.Add(
                    (
                        label,
                        new ResponseSchemaModel(status, HttpResponseDescription.For(status), schema)
                        {
                            IsProblem = isProblem,
                        }
                    )
                );
            }
        }

        var bodies = new List<ResponseSchemaModel>();
        var conflicts = new List<string>();

        foreach (var pair in declared)
        {
            if (pair.Value.Count == 1)
            {
                bodies.Add(pair.Value[0].Body);
            }
            else
            {
                conflicts.Add(
                    pair.Key.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        + "|"
                        + string.Join(" and ", pair.Value.Select(entry => entry.Name))
                );
            }
        }

        var read = new ConvertedErrorBodies(bodies, unread, conflicts);

        if (!read.IsEmpty)
        {
            model.ConvertedBodies = read;
        }
    }

    /// <summary>
    /// The names of the types whose declarations spell <c>ConvertsTo</c>, read from syntax.
    /// </summary>
    /// <remarks>
    /// Syntax first because this runs whenever the compilation changes, and binding every type's
    /// attributes to find the few that carry one would cost far more than reading names. Member
    /// bodies are not entered.
    /// </remarks>
    private static HashSet<string> CandidateNames(
        Compilation compilation,
        CancellationToken cancellationToken
    )
    {
        var names = new HashSet<string>(StringComparer.Ordinal);

        foreach (var tree in compilation.SyntaxTrees)
        {
            var root = tree.GetRoot(cancellationToken);

            foreach (
                var node in root.DescendantNodes(child =>
                    child
                        is CompilationUnitSyntax
                            or BaseNamespaceDeclarationSyntax
                            or TypeDeclarationSyntax
                )
            )
            {
                if (node is not TypeDeclarationSyntax type || type.AttributeLists.Count == 0)
                {
                    continue;
                }

                foreach (var list in type.AttributeLists)
                {
                    foreach (var declared in list.Attributes)
                    {
                        var name = declared.Name switch
                        {
                            SimpleNameSyntax simple => simple.Identifier.Text,
                            QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
                            AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text,
                            _ => null,
                        };

                        if (name is ConvertsToName or ConvertsToName + "Attribute")
                        {
                            names.Add(type.Identifier.Text);
                        }
                    }
                }
            }
        }

        return names;
    }

    private static bool IsMediaType(string value, string mediaType)
    {
        var separator = value.IndexOf(';');
        var bare = separator < 0 ? value : value.Substring(0, separator);

        return string.Equals(bare.Trim(), mediaType, StringComparison.OrdinalIgnoreCase);
    }
}
