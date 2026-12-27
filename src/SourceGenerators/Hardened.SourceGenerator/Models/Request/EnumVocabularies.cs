using System.Collections.Generic;
using System.Linq;
using Hardened.SourceGenerator.Shared;
using Microsoft.CodeAnalysis;

namespace Hardened.SourceGenerator.Models.Request;

/// <summary>
/// Every enum vocabulary reachable from a set of handlers.
/// </summary>
/// <remarks>
/// Beside the models rather than in Web/, because it has two consumers on different compile sets:
/// the wire-converter emitter, which only the web generator compiles, and the document writer,
/// which every generator wrapper compiles. Living in Web/ put a <c>Web.</c> reference into the
/// writer and broke the wrappers that take Models/ and OpenApiDocument/ without Web/ - a compile
/// error only those wrappers could see.
/// </remarks>
public static class EnumVocabularies
{
    /// <summary>
    /// The vocabulary an enum goes on the wire with, or null when it is left to System.Text.Json.
    /// </summary>
    /// <remarks>
    /// The one place a symbol becomes an <see cref="EnumVocabulary"/>, so a converter, a parameter
    /// binder and the document cannot resolve the same enum two ways. See
    /// <see cref="EnumWireNaming.NamingFor"/> for which enums get one and under what naming.
    /// </remarks>
    public static EnumVocabulary? For(INamedTypeSymbol enumType, IAssemblySymbol? application)
    {
        var naming = EnumWireNaming.NamingFor(enumType, application);

        if (naming == null)
        {
            return null;
        }

        var members = EnumWireNaming.Members(enumType, naming);

        if (members.Count == 0)
        {
            return null;
        }

        return new EnumVocabulary(
            "global::" + enumType.ToDisplayString(),
            enumType.Name,
            naming,
            members.Select(pair => new EnumWireValue(pair.Member, pair.Wire)).ToList()
        );
    }

    /// <summary>
    /// Every enum reachable from a handler's request, response or declared response set,
    /// deduplicated by qualified name.
    /// </summary>
    /// <remarks>
    /// One enum reached from two handlers resolves to the same vocabulary - it is a property of
    /// the type, not of the route.
    /// </remarks>
    public static IReadOnlyList<EnumVocabulary> Collect(IReadOnlyList<RequestHandlerModel> handlers)
    {
        var found = new SortedDictionary<string, EnumVocabulary>(System.StringComparer.Ordinal);

        foreach (var handler in handlers)
        {
            Add(found, handler.RequestSchema);
            Add(found, handler.ResponseSchema);

            foreach (var response in handler.ResponseSchemas)
            {
                Add(found, response.Schema);
            }

            // The parameter-bound enums, captured separately: a body walk cannot see them, and an
            // enum that appears only as a query, header or path value had no vocabulary at all -
            // no enum array in the document, no wire converter for the binder.
            foreach (var vocabulary in handler.ParameterEnums)
            {
                found[vocabulary.QualifiedName] = vocabulary;
            }
        }

        return found.Values.ToList();
    }

    private static void Add(IDictionary<string, EnumVocabulary> found, HandlerSchema? schema)
    {
        if (schema == null)
        {
            return;
        }

        foreach (var vocabulary in schema.Enums)
        {
            found[vocabulary.QualifiedName] = vocabulary;
        }
    }
}
