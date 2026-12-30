using CSharpAuthor;
using Hardened.Generation;
using Hardened.Generation.Models;
using Hardened.Idl;
using Hardened.SourceGenerator.Models.Request;
using Hardened.SourceGenerator.Requests;
using Hardened.SourceGenerator.Shared;

namespace Hardened.Idl.SourceGenerator;

/// <summary>
/// The description reader's entry point onto <see cref="SpecHandlerModelBuilder"/>, plus the
/// enrichment that only a described application has.
/// </summary>
/// <remarks>
/// <c>HandlerInfo</c> is internal to this assembly - it describes a <c>[Handler]</c> class the
/// build task found - so the two methods below cannot move to the spine with the rest. The bridge
/// itself has no idea they exist.
/// </remarks>
internal static class RequestModelBuilder
{
    public static List<RequestHandlerModel> BuildModels(
        ServiceSpecModel spec,
        string modelsNamespace,
        string servicesNamespace,
        string generatedNamespace,
        string validationNamespace
    ) =>
        SpecHandlerModelBuilder.BuildModels(
            spec,
            modelsNamespace,
            servicesNamespace,
            generatedNamespace,
            validationNamespace
        );

    internal static string DeriveControllerName(string interfaceName) =>
        SpecHandlerModelBuilder.DeriveControllerName(interfaceName);

    public static List<RequestHandlerModel> EnrichWithHandlerFilters(
        List<RequestHandlerModel> models,
        IReadOnlyList<HandlerInfo> handlerInfos
    )
    {
        if (handlerInfos.Count == 0)
            return models;

        var result = new List<RequestHandlerModel>(models.Count);

        foreach (var model in models)
        {
            var handlerInfo = FindHandlerInfo(model, handlerInfos);
            if (handlerInfo != null)
            {
                var filters = new List<AttributeModel>(model.Filters);

                // Find method-level filters matching this handler's method
                var responseInformation = model.ResponseInformation;
                var responseSchemas = model.ResponseSchemas;
                OperationDeclarations? declared = null;

                if (FindMethod(model, handlerInfo) is { } methodFilter)
                {
                    filters.AddRange(methodFilter.Filters);

                    // Which view renders a response is how the operation is fulfilled, not part of
                    // the contract it publishes - so it is read from the implementation and there
                    // is nothing in the document to override or be overridden by.
                    if (methodFilter.OutputType != null)
                    {
                        responseInformation = responseInformation with
                        {
                            OutputType = methodFilter.OutputType,
                        };
                    }

                    // Narrowed here, where the operation's verb and response shape are known.
                    // HandlerSelector read the implementation's syntax and had neither.
                    declared = methodFilter.Declared.For(
                        model.Name.Method,
                        responseInformation.IsAsyncEnumerable
                    );

                    responseSchemas = declared.WithHeaders(
                        WithRefusals(responseSchemas, declared.Refusals)
                    );
                }

                // After the method's, as the attribute-routed generator emits them. Metadata order
                // is precedence: the first [Timeout] is the one that applies, so the class's used
                // to beat the method's here while the method's won on a code-first handler.
                filters.AddRange(handlerInfo.ClassFilters);

                // Through WithFilters, which carries every settable member, rather than a second
                // hand-rolled copy. This used to restate the members one by one, and each field
                // added to the model was silently dropped here until someone noticed - the tag's
                // description was the latest. One copy site is the fix, not a longer list.
                var enriched = model.WithFilters(filters, responseInformation, responseSchemas);

                if (declared != null)
                {
                    enriched.DeclaredHeaderParameters = declared.HeaderParameters();

                    // For the same reason the attribute-routed path sets it: a success the
                    // document writes from the return type has no ResponseSchemas entry to carry
                    // a header on. Every described operation declares its responses, so this is
                    // usually empty - and symmetry is cheaper than working out when it is not.
                    enriched.SingleResponseHeaders = declared.Headers(
                        enriched.ResponseInformation.DefaultStatusCode ?? 200,
                        System.Array.Empty<Hardened.Generation.Models.ResponseHeaderModel>()
                    );
                }

                result.Add(enriched);
            }
            else
            {
                result.Add(model);
            }
        }

        return result;
    }

    /// <summary>
    /// The contract's responses plus the ones the implementation's guards can answer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The contract wins on a status both name. A described 429 carries the author's wording and
    /// the body their document declared; the attribute's is the framework's fallback for a
    /// contract that said nothing, and replacing one with the other would make writing the
    /// response down cost its description.
    /// </para>
    /// <para>
    /// Which is the whole of the difference from the attribute-routed path, where nothing else
    /// declares these and <c>FilterResponseSelector</c>'s answer stands alone.
    /// </para>
    /// <para>
    /// Appended rather than merged into status order, because the declared order is the
    /// document's and reordering it here would rewrite every described operation's responses to
    /// fix three that were missing. <c>FilterResponseSelector</c> hands these over in status
    /// order already.
    /// </para>
    /// </remarks>
    private static IReadOnlyList<ResponseSchemaModel> WithRefusals(
        IReadOnlyList<ResponseSchemaModel> declared,
        IReadOnlyList<ResponseSchemaModel> refusals
    )
    {
        if (refusals.Count == 0)
        {
            return declared;
        }

        var merged = new List<ResponseSchemaModel>(declared);

        foreach (var refusal in refusals)
        {
            var already = false;

            foreach (var response in declared)
            {
                if (response.Status == refusal.Status)
                {
                    already = true;

                    break;
                }
            }

            if (!already)
            {
                merged.Add(refusal);
            }
        }

        return merged;
    }

    /// <summary>
    /// What is declared on the method that implements this operation, or null when it declares
    /// nothing.
    /// </summary>
    /// <remarks>
    /// Matched on the service it implements as well as on its name. The first method of the name
    /// can be an overload, and taking that one dropped the operation's own authorization attribute
    /// with no diagnostic. The parameters decide only between two methods that could each implement
    /// a service the semantic model did not resolve.
    /// </remarks>
    private static HandlerMethodFilterInfo? FindMethod(
        RequestHandlerModel model,
        HandlerInfo handlerInfo
    )
    {
        var implementing = handlerInfo
            .MethodFilters.Where(method =>
                string.Equals(method.MethodName, model.HandlerMethod, StringComparison.Ordinal)
                && method.Implements.Contains(model.ControllerType.Name)
            )
            .ToList();

        return implementing.FirstOrDefault(method =>
                method.ParameterCount == model.RequestParameterInformationList.Count
            ) ?? implementing.FirstOrDefault();
    }

    /// <summary>
    /// The handler implementing this operation's service, wherever it sits in the base list.
    /// </summary>
    /// <remarks>
    /// This compared against the first base-list entry alone, so a handler declaring a base class -
    /// which C# requires to come first - matched nothing and lost every filter and
    /// <c>[Output&lt;T&gt;]</c> written on it, silently.
    /// </remarks>
    private static HandlerInfo? FindHandlerInfo(
        RequestHandlerModel model,
        IReadOnlyList<HandlerInfo> handlerInfos
    )
    {
        foreach (var info in handlerInfos)
        {
            foreach (var candidate in info.InterfaceCandidates)
            {
                if (candidate.Name == model.ControllerType.Name)
                {
                    return info;
                }
            }
        }

        return null;
    }
}
