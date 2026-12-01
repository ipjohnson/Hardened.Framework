using System.CodeDom.Compiler;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using CSharpAuthor;
using Hardened.SourceGenerator.Links;
using Hardened.SourceGenerator.Models.Request;
using Hardened.SourceGenerator.OpenApiDocument;
using Hardened.SourceGenerator.Requests;
using Hardened.SourceGenerator.Shared;
using Hardened.SourceGenerator.Web.Authorization;
using Hardened.SourceGenerator.Web.Routing;
using Microsoft.CodeAnalysis;
using static CSharpAuthor.SyntaxHelpers;

namespace Hardened.SourceGenerator.Web;

public static class RoutingTableGenerator
{
    /// <summary>
    /// The name of the <c>ref</c> parameter every emitted node method threads, and the argument
    /// each one passes on.
    /// </summary>
    /// <remarks>
    /// A route's token values belong to the request, not to what the table found, so the table is
    /// handed somewhere to put them rather than allocating a collection to carry them back up. The
    /// leaf assigns the whole struct - it is the only node that knows how many tokens the matched
    /// route has and what they are called - and each wildcard writes its own position into the
    /// caller's storage as the match unwinds.
    /// </remarks>
    private const string PathTokensParameter = "pathTokens";

    /// <summary>Passing the destination on: <c>ref pathTokens</c>.</summary>
    private static readonly IOutputComponent PathTokensArgument = CodeOutputComponent.Get(
        "ref " + PathTokensParameter
    );

    /// <summary>Writing through it: <c>pathTokens.SetValue(...)</c>.</summary>
    private static readonly InstanceDefinition PathTokens = new(PathTokensParameter);

    /// <summary>
    /// Adds the token destination to a method the route walk emits.
    /// </summary>
    private static ParameterDefinition AddPathTokensParameter(MethodDefinition method)
    {
        var parameter = method.AddParameter(
            KnownTypes.Requests.PathTokenCollection,
            PathTokensParameter
        );

        parameter.Modifier = ParameterModifier.Ref;

        return parameter;
    }

    /// <summary>
    /// Whether this table matches without regard to case, from <c>[CaseInsensitiveRoutes]</c> on
    /// the entry point.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Static, and set at the top of each emit. Every method below would otherwise have to thread
    /// it through, including several that recurse - and the value is fixed for the whole of one
    /// table, since the attribute is on the entry point the table belongs to.
    /// </para>
    /// <para>
    /// A generator's source output runs one entry point at a time on one thread, so this is not
    /// shared state between concurrent emits in practice. It is a deliberate trade: the alternative
    /// is a parameter on a dozen private methods carrying one bool that is constant per call tree.
    /// </para>
    /// </remarks>
    [ThreadStatic]
    private static bool _caseInsensitive;

    /// <summary>
    /// The <c>[RouteConstraint]</c> methods the application declared, on the same terms as
    /// <see cref="_caseInsensitive"/>.
    /// </summary>
    [ThreadStatic]
    private static IReadOnlyList<RouteConstraintModel>? _constraints;

    /// <summary>
    /// The entry point's <c>[BasePath]</c>, on the same terms as <see cref="_constraints"/>.
    /// </summary>
    /// <remarks>
    /// Held here so the handler construction sites can compose it onto each route. A handler class
    /// is generated from its own declarations and cannot see the module's base path, so without
    /// this it reports the path it was declared with rather than the one it answers on.
    /// </remarks>
    [ThreadStatic]
    private static string? _basePath;

    /// <param name="catalog">
    /// The handler catalog a route registered at startup resolves through, already emitted by the
    /// caller, or null where the compilation declares no <c>IRouteRegistration</c>. Passed in rather
    /// than built here for the reason <see cref="RoutingTableOptions.AdditionalRegistrations"/>
    /// gives, and for one more: the emitter would otherwise be compiled into every generator that
    /// shares this route walk, including the described one, which never registers a route.
    /// </param>
    public static void GenerateRoute(
        SourceProductionContext context,
        (EntryPointSelector.Model Left, ImmutableArray<RequestHandlerModel> Right) models,
        WebGeneratorOptions? options = null,
        IReadOnlyList<RouteConstraintModel>? constraints = null,
        (string Source, IReadOnlyList<IOutputComponent> Registrations)? catalog = null,
        OpenApiDocument.OpenApiDocumentGenerator.SplitDocument? split = null
    )
    {
        _constraints = constraints;

        options ??= WebGeneratorOptions.Default;

        // Handlers that were not generated must not be routed to. Routing to one would emit a
        // table referencing a handler class that does not exist - uncompilable output, which is
        // worse than the missing route. Skipped silently: WebExecutionHandlerCodeGenerator has
        // already reported each one, and it runs per handler rather than per table.
        var routable = models.Right.Where(handler => !handler.CannotBeEmitted()).ToList();

        // Before anything is emitted. An ambiguous pair still produces a table - one of the two
        // routes simply becomes unreachable for some values - so reporting is the only thing that
        // makes it visible, and the build fails on it by default.
        AmbiguousRouteDiagnostics.ReportAmbiguousRoutes(
            context,
            routable,
            GetBasePath(models.Left),
            AmbiguousRouteDiagnostics.Severity(options.AmbiguousRoutes)
        );

        // Per handler, and before its dispatch is emitted. A case set the document cannot describe
        // unambiguously still produces a switch that compiles and runs - the ambiguity is in the
        // shipped contract rather than in the generated code, which is exactly why nothing else
        // would ever surface it.
        foreach (var handler in routable)
        {
            var name = handler.ControllerType.Name + "." + handler.HandlerMethod;

            ResponseModelDiagnostics.ReportCaseSetFindings(
                context,
                name,
                handler.ResponseInformation.UnionDiagnostic
            );

            // A framing on a handler with nothing to frame compiles and runs too, as a buffered
            // JSON response, which is why the attribute's promise of a build error is kept here
            // rather than left to be found in an environment.
            StreamFramingDiagnostics.Report(
                context,
                name,
                handler.ResponseInformation.StreamFramingDiagnostic
            );

            // A model declared as something nothing here writes is a warning, because the host may
            // register the serializer. Bytes with no declaration is an error, reported at the
            // handler by WebIncrementalGenerator.
            ContentTypeDiagnostics.Report(
                context,
                name,
                handler.ResponseInformation.UnproducibleContentTypeDiagnostic,
                options.WritableContentTypes
            );
        }

        // Per application, because the store is: [CacheResponse] on a handler and the module
        // attribute that registers a store are written in different files, and only this
        // production holds both.
        ResponseCacheStoreDiagnostics.Report(context, models.Left, routable);

        // A scheme-shape attribute somewhere nothing reads it is a silent no-op - the build was
        // green, nothing published, and the author had no way to learn the working spelling.
        SecuritySchemeDiagnostics.ReportMisplacedSchemes(
            context,
            MisplacedSchemeFindings(models.Left, routable)
        );

        // Before the document is written, because an unrecognised version has no answer to fall
        // back to - see OpenApiVersionDiagnostics.ReportUnknownVersion.
        var version = OpenApiVersionFacts.Parse(options.OpenApiVersion);

        if (version == null)
        {
            OpenApiVersionDiagnostics.ReportUnknownVersion(context, options.OpenApiVersion!);
        }

        var outputString = GenerateCSharpRouteFile(
            models.Left,
            routable,
            context.CancellationToken,
            new RoutingTableOptions
            {
                AdditionalRegistrations = catalog is { } declared
                    ? declared.Registrations
                    : Array.Empty<IOutputComponent>(),
            }
        );

        var fileName = models.Left.EntryPointType.Name + ".Routing";

        context.AddSource(fileName, GeneratedSource.Header(outputString));

        // Its own file rather than a class inside the routing table, so an entry point that
        // registers nothing generates the same bytes it always did.
        if (catalog is { } emitted)
        {
            context.AddSource(
                models.Left.EntryPointType.Name + ".RouteHandlers",
                GeneratedSource.Header(emitted.Source)
            );
        }

        var documentVersion = version ?? OpenApiVersionFacts.Default;

        // Only for an entry point that asked. The document used to be emitted unconditionally on
        // the grounds that it cost one string, which understated it - see OpenApiDocumentSource -
        // and an application that does not serve one now does not carry one.
        OpenApiDocumentDiagnostics.ReportDuplicateOperationIds(context, routable);
        OpenApiDocumentDiagnostics.ReportSchemaNameCollisions(context, routable);

        if (OpenApiDocumentFeature.Path(models.Left) is { } documentPath)
        {
            // An empty document is the one outcome that looks like success from every angle: the
            // build is clean, the route answers 200, and the reference page renders an API with no
            // operations. Said out loud, because the alternative is discovering it from a client
            // generator that produced nothing.
            if (routable.Count == 0)
            {
                OpenApiDocumentDiagnostics.ReportEmptyDocument(
                    context,
                    models.Left.EntryPointType.Name,
                    documentPath
                );
            }

            // Before 3.2 the document can say a streamed response is many of the item, as an array
            // under schema, but not that they arrive one after another. The handler is named so the
            // trade is not silent.
            if (!OpenApiVersionFacts.SupportsItemSchema(documentVersion))
            {
                foreach (var handler in routable)
                {
                    if (handler.ResponseInformation.IsAsyncEnumerable)
                    {
                        OpenApiVersionDiagnostics.ReportStreamNeedsItemSchema(
                            context,
                            handler.ControllerType.Name + "." + handler.HandlerMethod,
                            documentVersion
                        );
                    }
                }
            }

            context.AddSource(
                models.Left.EntryPointType.Name + ".OpenApiDocument",
                GeneratedSource.Header(
                    OpenApiDocumentSource.Write(
                        models.Left,
                        routable,
                        GetBasePath(models.Left),
                        documentVersion,
                        identity: null,
                        split
                    )
                )
            );
        }

        // From the same models the table came from, and unconditionally: links have no third-party
        // dependency, and the common case is an API with no views that still wants them for
        // Location headers - which are exactly the strings that rot.
        LinkGenerator.Generate(context, models.Left, routable, GetBasePath(models.Left));
    }

    /// <summary>
    /// Every misplaced scheme-shape attribute in this table's reach: each handler's findings, and
    /// the entry point's own attribute list - the module position, which no handler transform
    /// sees.
    /// </summary>
    private static IEnumerable<IReadOnlyList<string>> MisplacedSchemeFindings(
        EntryPointSelector.Model appModel,
        IReadOnlyList<RequestHandlerModel> handlers
    )
    {
        foreach (var handler in handlers)
        {
            if (handler.MisplacedSchemeAttributes.Count > 0)
            {
                yield return handler.MisplacedSchemeAttributes;
            }
        }

        if (appModel.AttributeModels == null)
        {
            yield break;
        }

        foreach (var attribute in appModel.AttributeModels)
        {
            var name = attribute.TypeDefinition.Name;

            if (
                name.StartsWith("HttpAuthenticationScheme", System.StringComparison.Ordinal)
                || name.StartsWith("ApiKeyAuthenticationScheme", System.StringComparison.Ordinal)
                || name.StartsWith("OAuth2AuthenticationScheme", System.StringComparison.Ordinal)
            )
            {
                yield return new[] { appModel.EntryPointType.Name + "|" + name };
            }
        }
    }

    public static string GenerateCSharpRouteFile(
        EntryPointSelector.Model appModel,
        IReadOnlyList<RequestHandlerModel> handlers,
        CancellationToken cancellationToken,
        RoutingTableOptions? options = null
    )
    {
        options ??= RoutingTableOptions.Default;

        if (options.Constraints != null)
        {
            _constraints = options.Constraints;
        }

        _caseInsensitive = IsCaseInsensitive(appModel);
        _basePath = options.UseEntryPointBasePath ? GetBasePath(appModel) : "";

        var applicationFile = new CSharpFileDefinition(appModel.EntryPointType.Namespace);

        // AddSingleton/AddTransient are extension methods, and an extension method is reachable
        // only through a using of its namespace - global:: cannot name one.
        applicationFile.AddUsingNamespace(
            KnownTypes.Namespace.Microsoft.Extensions.DependencyInjection
        );

        CreateRoutingTable(appModel, handlers, applicationFile, cancellationToken, options);

        var outputContext = options.TypeOutputMode is { } mode
            ? new OutputContext(new OutputContextOptions { TypeOutputMode = mode })
            : new OutputContext();

        applicationFile.WriteOutput(outputContext);

        return outputContext.Output();
    }

    private static void CreateRoutingTable(
        EntryPointSelector.Model appModel,
        IReadOnlyList<RequestHandlerModel> endPointModels,
        CSharpFileDefinition applicationFile,
        CancellationToken cancellationToken,
        RoutingTableOptions options
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var appClass = applicationFile.AddClass(appModel.EntryPointType.Name);

        appClass.Modifiers |= ComponentModifier.Partial;

        var routingClass = appClass.AddClass(options.ClassName);

        CreateConstructor(routingClass);

        routingClass.Modifiers |= ComponentModifier.Private;

        routingClass.AddBaseType(KnownTypes.Web.IWebExecutionRequestHandlerProvider);

        if (options.ExcludeFromCodeCoverage)
        {
            routingClass.AddAttribute(
                TypeDefinition.Get("System.Diagnostics.CodeAnalysis", "ExcludeFromCodeCoverage")
            );
        }

        ImplementHandlerMethod(appModel, routingClass, endPointModels, cancellationToken);

        var routingType = TypeDefinition.Get(
            appModel.EntryPointType.Namespace,
            appModel.EntryPointType.Name + "." + options.ClassName
        );

        // Before the DI method, which registers what these emit.
        var enums = EnumWireConverterEmitter.Collect(endPointModels);

        EnumWireConverterEmitter.Emit(appClass, enums);

        var eventStreams = ServerSentEventManifestEmitter.Collect(endPointModels, _basePath);

        ServerSentEventManifestEmitter.Emit(appClass, eventStreams);

        var rateLimited = RateLimitManifestEmitter.Collect(
            endPointModels,
            appModel.FilterDeclarations,
            _basePath
        );

        RateLimitManifestEmitter.Emit(appClass, rateLimited);

        ApplicationFilterEmitter.Emit(appClass, appModel.FilterDeclarations);

        GenerateDependencyInjection(
            appClass,
            routingType,
            appModel,
            endPointModels,
            enums,
            eventStreams,
            rateLimited,
            cancellationToken,
            options
        );
    }

    /// <summary>
    /// Whether the entry point or any handler declares <c>[Cors]</c>, in either form.
    /// </summary>
    /// <remarks>
    /// A described handler's list already carries what its implementation declared, so one check
    /// covers both tables.
    /// </remarks>
    private static bool DeclaresCors(
        EntryPointSelector.Model applicationModel,
        IReadOnlyList<RequestHandlerModel> handlers
    ) =>
        applicationModel.FilterDeclarations.Any(IsCors)
        || handlers.Any(handler => handler.Filters.Any(IsCors));

    private static bool IsCors(AttributeModel attribute) =>
        attribute.TypeDefinition.Namespace == KnownTypes.Web.CorsAttribute.Namespace
        && attribute.TypeDefinition.Name == KnownTypes.Web.CorsAttribute.Name;

    private static void CreateConstructor(ClassDefinition appClass)
    {
        var field = appClass.AddField(typeof(IServiceProvider), "_rootServiceProvider");

        var constructor = appClass.AddConstructor();

        var parameter = constructor.AddParameter(typeof(IServiceProvider), "serviceProvider");

        constructor.Assign(parameter).To(field.Instance);
    }

    private static void GenerateDependencyInjection(
        ClassDefinition classDefinition,
        ITypeDefinition routingTableType,
        EntryPointSelector.Model applicationModel,
        IReadOnlyList<RequestHandlerModel> webEndPointModels,
        IReadOnlyList<EnumVocabulary> enums,
        IReadOnlyList<string> eventStreams,
        IReadOnlyList<string> rateLimited,
        CancellationToken cancellationToken,
        RoutingTableOptions options
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var templateField = classDefinition.AddField(typeof(int), options.DependencyFieldName);

        templateField.Modifiers |= ComponentModifier.Static | ComponentModifier.Private;
        templateField.AddUsingNamespace(KnownTypes.Namespace.DependencyModules.Runtime.Helpers);
        templateField.InitializeValue = new CodeOutputComponent(
            $"DependencyRegistry<{classDefinition.Name}>.Add({options.DependencyMethodName})"
        );
        templateField.AddAttribute(
            TypeDefinition.Get("System.Diagnostics.CodeAnalysis", "DynamicDependency"),
            $"nameof({options.DependencyMethodName})"
        );

        var diMethod = classDefinition.AddMethod(options.DependencyMethodName);

        diMethod.Modifiers |= ComponentModifier.Static | ComponentModifier.Private;

        var serviceCollection = diMethod.AddParameter(
            KnownTypes.DI.IServiceCollection,
            "serviceCollection"
        );

        diMethod.AddIndentedStatement(
            serviceCollection.InvokeGeneric(
                "AddSingleton",
                new[] { KnownTypes.Web.IWebExecutionRequestHandlerProvider, routingTableType }
            )
        );

        // Only where the entry point declares a filter. Registered rather than handed to each
        // handler, because ExecutionHelper composes every chain and a handler class is generated
        // from its own declarations and cannot name its entry point.
        if (applicationModel.FilterDeclarations.Count > 0)
        {
            diMethod.AddIndentedStatement(
                serviceCollection.InvokeGeneric(
                    "AddSingleton",
                    new[]
                    {
                        KnownTypes.Requests.IApplicationFilterDeclarations,
                        TypeDefinition.Get(
                            applicationModel.EntryPointType.Namespace,
                            applicationModel.EntryPointType.Name
                                + "."
                                + ApplicationFilterEmitter.ContainerName
                        ),
                    }
                )
            );
        }

        // Only where a route or the entry point declares [Cors]. Its presence moves CORS from the
        // whole application to the routes that declare it, so an application declaring none keeps
        // what it had.
        if (DeclaresCors(applicationModel, webEndPointModels))
        {
            diMethod.AddIndentedStatement(
                serviceCollection.InvokeGeneric(
                    "AddSingleton",
                    new[] { KnownTypes.Web.CorsManifest }
                )
            );
        }

        // Only where a handler is framed as events, so an application with none generates exactly
        // what it generated before this existed.
        if (eventStreams.Count > 0)
        {
            diMethod.AddIndentedStatement(
                serviceCollection.InvokeGeneric(
                    "AddSingleton",
                    new[]
                    {
                        KnownTypes.Requests.IServerSentEventManifest,
                        TypeDefinition.Get(
                            applicationModel.EntryPointType.Namespace,
                            applicationModel.EntryPointType.Name
                                + "."
                                + ServerSentEventManifestEmitter.ContainerName
                        ),
                    }
                )
            );
        }

        // Only where a handler is rate limited, for the same reason.
        if (rateLimited.Count > 0)
        {
            diMethod.AddIndentedStatement(
                serviceCollection.InvokeGeneric(
                    "AddSingleton",
                    new[]
                    {
                        KnownTypes.Requests.IRateLimitManifest,
                        TypeDefinition.Get(
                            applicationModel.EntryPointType.Namespace,
                            applicationModel.EntryPointType.Name
                                + "."
                                + RateLimitManifestEmitter.ContainerName
                        ),
                    }
                )
            );
        }

        // The service-wide negotiation policy, from [ContentNegotiation] on the entry point. There
        // is no description to consult here; the spec-first table reads both. Same helper either
        // way, so an application says it once and means the same thing.
        var negotiation = Routing.ContentNegotiationRegistration.Statement(
            applicationModel.AttributeModels,
            ""
        );

        if (negotiation != null)
        {
            diMethod.AddIndentedStatement(new CodeOutputComponent(negotiation));
        }

        // And what a failed request answers with, from [ErrorBodies] in the same place.
        var errorBodies = Routing.ErrorBodyRegistration.Statement(
            applicationModel.AttributeModels,
            ""
        );

        if (errorBodies != null)
        {
            diMethod.AddIndentedStatement(new CodeOutputComponent(errorBodies));
        }

        if (options.RegisterControllerTypes)
        {
            // Static handlers excluded rather than their declaring types, which is what makes a
            // controller holding both kinds still register: its instance handlers keep it in the
            // list. A type left with only static handlers is registered by nobody and resolved by
            // nobody, and where that type is a static class the registration would not compile.
            var distinctControllers = webEndPointModels
                .Where(model => !model.IsStatic)
                .Select(model => model.ControllerType)
                .Distinct();

            foreach (var controllerType in distinctControllers)
            {
                cancellationToken.ThrowIfCancellationRequested();

                diMethod.AddIndentedStatement(
                    serviceCollection.InvokeGeneric("AddTransient", new[] { controllerType })
                );
            }
        }

        RegisterLinks(diMethod, serviceCollection, applicationModel, webEndPointModels);

        RegisterOpenApiDocument(diMethod, serviceCollection, applicationModel, classDefinition);

        RegisterEnabledModules(diMethod, serviceCollection, applicationModel);

        RegisterAuthorizationPosture(diMethod, serviceCollection, applicationModel);

        RegisterEnumWireConverters(diMethod, serviceCollection, applicationModel, enums);

        Validation.ParameterValidatorRegistration.Write(
            diMethod,
            serviceCollection,
            webEndPointModels,
            cancellationToken
        );

        // Last, and already emitted by the caller. See RoutingTableOptions for why this is a list
        // of statements rather than a hook.
        foreach (var registration in options.AdditionalRegistrations)
        {
            diMethod.AddIndentedStatement(registration);
        }
    }

    /// <summary>
    /// The generated enum converters, as the serializers and the parameter binder consume them.
    /// </summary>
    /// <remarks>
    /// Two registrations for one vocabulary, because a value reaches the application by two routes
    /// that share nothing: a JSON body resolves through the type-info chain, and a path or query
    /// value is text the binder converts. An enum registered for only the first is one whose body
    /// accepts <c>"in-progress"</c> while <c>?priority=in-progress</c> is answered 400.
    /// </remarks>
    private static void RegisterEnumWireConverters(
        MethodDefinition diMethod,
        ParameterDefinition serviceCollection,
        EntryPointSelector.Model applicationModel,
        IReadOnlyList<EnumVocabulary> enums
    )
    {
        if (enums.Count == 0)
        {
            return;
        }

        var container =
            "global::"
            + applicationModel.EntryPointType.Namespace
            + "."
            + applicationModel.EntryPointType.Name
            + "."
            + EnumWireConverterEmitter.ContainerName;

        diMethod.AddIndentedStatement(
            new CodeOutputComponent(
                serviceCollection.Name
                    + ".AddSingleton(typeof(global::System.Text.Json.Serialization.Metadata.IJsonTypeInfoResolver), "
                    + container
                    + ".Resolver.Instance)"
            )
        );

        diMethod.AddIndentedStatement(
            new CodeOutputComponent(
                "foreach (var stringConverter in "
                    + container
                    + ".StringConverters) { "
                    + serviceCollection.Name
                    + ".AddSingleton(typeof(global::Hardened.Requests.Abstract.Serializer.IStringConverter), "
                    + "stringConverter); }"
            )
        );
    }

    /// <summary>
    /// Turns on the default-deny posture when the application asked for it.
    /// </summary>
    /// <remarks>
    /// The other half of <c>[RequireAuthorization]</c>. The diagnostic reports what the generator can
    /// see; this makes the runtime deny what it cannot - a handler from a referenced assembly was
    /// never analysed here, and is still guarded.
    /// </remarks>
    private static void RegisterAuthorizationPosture(
        MethodDefinition diMethod,
        ParameterDefinition serviceCollection,
        EntryPointSelector.Model applicationModel
    )
    {
        if (!RequireAuthorizationDiagnostics.IsRequired(applicationModel))
        {
            return;
        }

        // The extension called statically, because generated code carries none of the consumer's
        // using directives - the same reason RegisterEnabledModules spells its call out in full.
        diMethod.AddIndentedStatement(
            CodeOutputComponent.Get(
                "global::Hardened.Requests.Runtime.Authorization.AuthorizationServiceCollectionExtensions"
                    + ".RequireAuthorization("
                    + serviceCollection.Name
                    + ")"
            )
        );
    }

    /// <summary>
    /// The generated links type, so a handler can take it as a constructor parameter.
    /// </summary>
    /// <remarks>
    /// Transient rather than singleton: it holds an <c>ILinkContext</c>, and a host that learns the
    /// scheme and authority from the request it is answering registers a scoped one. Resolving a
    /// singleton that captured a scoped dependency is the failure eager container validation exists
    /// to catch.
    /// </remarks>
    private static void RegisterLinks(
        MethodDefinition diMethod,
        ParameterDefinition serviceCollection,
        EntryPointSelector.Model applicationModel,
        IReadOnlyList<RequestHandlerModel> webEndPointModels
    )
    {
        diMethod.AddIndentedStatement(
            serviceCollection.InvokeGeneric(
                "AddTransient",
                new[] { LinkGenerator.LinksType(applicationModel) }
            )
        );
    }

    /// <summary>
    /// Serves the generated document, when the entry point enabled it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Emitted here rather than written by hand because it is the only place both halves exist: the
    /// document is a member of this entry point's own generated partial, and nothing outside this
    /// generator can name it. An attribute argument could not carry it either - it is
    /// <c>static readonly</c> rather than <c>const</c>, so it is not a compile-time constant.
    /// </para>
    /// <para>
    /// Registered ahead of the routing table, which is consulted first because providers are read in
    /// reverse registration order - so a route the application declares at this path shadows the
    /// document rather than colliding with it, matching how the health endpoints behave.
    /// </para>
    /// </remarks>
    private static void RegisterOpenApiDocument(
        MethodDefinition diMethod,
        ParameterDefinition serviceCollection,
        EntryPointSelector.Model applicationModel,
        ClassDefinition classDefinition
    )
    {
        var path = OpenApiDocumentFeature.Path(applicationModel);

        if (path == null)
        {
            return;
        }

        diMethod.AddIndentedStatement(
            serviceCollection.InvokeGeneric(
                "AddSingleton",
                new[] { KnownTypes.Web.IWebExecutionRequestHandlerProvider },
                CodeOutputComponent.Get(
                    // A factory rather than an instance. The provider builds its chain through
                    // ExecutionHelper - which is where conventions are applied and the global filter
                    // registry is asked for this handler's guard - and that needs the container.
                    "serviceProvider => new global::Hardened.Web.Runtime.OpenApi.OpenApiDocumentProvider("
                        + "serviceProvider, "
                        + classDefinition.Name
                        + "."
                        + OpenApiDocumentSource.DocumentMemberPath
                        + ", \""
                        + path.Replace("\\", "\\\\").Replace("\"", "\\\"")
                        + "\")"
                )
            )
        );
    }

    /// <summary>
    /// The registrations of any <c>[Enable&lt;T&gt;]</c> marker that is also a DependencyModules
    /// module.
    /// </summary>
    /// <remarks>
    /// <para>
    /// So a feature that ships services and a generated type is one attribute rather than two.
    /// <c>AddModule</c> is DependencyModules' own entry point and goes through the module's
    /// <c>PopulateServiceCollection</c>, which composes its nested modules, decorators and features
    /// exactly as applying its attribute would.
    /// </para>
    /// <para>
    /// What differs is position: these arrive with the other generated registrations rather than
    /// where the attribute was written, which matters only for a module deliberately overriding a
    /// registration made by another.
    /// </para>
    /// </remarks>
    private static void RegisterEnabledModules(
        MethodDefinition diMethod,
        ParameterDefinition serviceCollection,
        EntryPointSelector.Model applicationModel
    )
    {
        foreach (var feature in applicationModel.EnabledFeatures)
        {
            if (!feature.IsDependencyModule)
            {
                continue;
            }

            // The extension called statically, because generated code carries none of the
            // consumer's using directives and DependencyModules.Runtime is not one of the few this
            // file imports.
            diMethod.AddIndentedStatement(
                CodeOutputComponent.Get(
                    "global::DependencyModules.Runtime.ServiceCollectionExtensions.AddModule("
                        + serviceCollection.Name
                        + ", new global::"
                        + feature.MarkerType.Namespace
                        + "."
                        + feature.MarkerType.Name
                        + "())"
                )
            );
        }
    }

    private static void ImplementHandlerMethod(
        EntryPointSelector.Model appModel,
        ClassDefinition routingClass,
        IReadOnlyList<RequestHandlerModel> endPointModels,
        CancellationToken cancellationToken
    )
    {
        var handlerMethod = routingClass.AddMethod("GetExecutionRequestHandler");

        handlerMethod.SetReturnType(KnownTypes.Web.RequestHandlerInfo.MakeNullable());

        var context = handlerMethod.AddParameter(KnownTypes.Requests.IExecutionContext, "context");

        AddPathTokensParameter(handlerMethod);

        // Two ways a request can name an operation, and an application may serve both.
        var dispatched = new List<RequestHandlerModel>();
        var routed = new List<RequestHandlerModel>();

        foreach (var model in endPointModels)
        {
            (model.Name.IsDispatched ? dispatched : routed).Add(model);
        }

        // Header dispatch first, and that order is a decision rather than an accident: an awsJson
        // service sends every operation to POST /, so a path tree consulted first would match that
        // route for one of them and answer the wrong handler for all the others.
        if (dispatched.Count > 0)
        {
            WriteDispatchTable(routingClass, handlerMethod, context, dispatched);
        }

        // Nothing left to route: no tree is built over an empty list.
        if (routed.Count == 0)
        {
            handlerMethod.Return(Null());

            return;
        }

        handlerMethod
            .Assign(context.Property("Request").Property("Path").Invoke("AsSpan"))
            .ToVar("pathSpan");

        WriteRoutingTable(
            appModel,
            routingClass,
            handlerMethod,
            routed,
            context.Property("Request").Property("Method"),
            cancellationToken
        );
    }

    /// <summary>
    /// Selects a handler by an exact token carried in a request header.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the whole of RPC-style routing, and it is cheaper than the route tree rather than an
    /// addition to it: a switch over string literals is compiled to a computed hash and a jump, with
    /// no span slicing, no wildcard nodes, no ambiguity to diagnose and no verb fallback. The
    /// existing tree exists because a path has structure; a target does not.
    /// </para>
    /// <para>
    /// Grouped by header because the header is a property of the protocol and an application may
    /// serve two, which is the same reason the header is carried on the model rather than assumed to
    /// be X-Amz-Target.
    /// </para>
    /// <para>
    /// Without this, a dispatched model reaching this generator was routed by its path instead —
    /// and every awsJson operation declares POST /, so the switch came out with the same case label
    /// on each one. That is CS0152, so the failure was a build error rather than a wrong route.
    /// </para>
    /// </remarks>
    private static void WriteDispatchTable(
        ClassDefinition routingClass,
        MethodDefinition handlerMethod,
        ParameterDefinition context,
        IReadOnlyList<RequestHandlerModel> dispatched
    )
    {
        var headers = new List<string>();

        foreach (var model in dispatched)
        {
            if (!headers.Contains(model.Name.DispatchHeader!))
            {
                headers.Add(model.Name.DispatchHeader!);
            }
        }

        for (var i = 0; i < headers.Count; i++)
        {
            var header = headers[i];
            var values = "dispatchValues" + (i == 0 ? "" : i.ToString());

            var ifHeader = handlerMethod.If(
                $"{context.Name}.Request.Headers.TryGetValue(\"{header}\", out var {values})"
            );

            var switchBlock = ifHeader.Switch(
                new CodeOutputComponent($"{values}.ToString()") { Indented = false }
            );

            foreach (var model in dispatched)
            {
                if (model.Name.DispatchHeader != header)
                {
                    continue;
                }

                var caseStatement = switchBlock.AddCase(QuoteString(model.Name.DispatchKey!));

                // The same lazily built record the route leaves answer with, so a dispatched
                // handler and a routed one are built and reused identically. No path tokens by
                // construction: the route carries no template.
                caseStatement.Return(
                    CachedInfo(
                        routingClass,
                        model.InvokeHandlerType,
                        New(model.InvokeHandlerType, "_rootServiceProvider")
                    )
                );
            }
        }
    }

    private static void WriteRoutingTable(
        EntryPointSelector.Model appModel,
        ClassDefinition routingClass,
        MethodDefinition handlerMethod,
        IReadOnlyList<RequestHandlerModel> endPointModels,
        InstanceDefinition methodString,
        CancellationToken cancellationToken
    )
    {
        var routeNode = GetRoutingNodes(appModel, endPointModels, cancellationToken);

        var routeTestMethod = WriteRouteNode(routingClass, routeNode, 0, cancellationToken);

        handlerMethod.Return(
            Invoke(routeTestMethod, "pathSpan", 0, methodString, PathTokensArgument)
        );
    }

    private static string WriteRouteNode(
        ClassDefinition routingClass,
        RouteTreeNode<RequestHandlerModel> routeNode,
        int pathIndex,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var path = routeNode.Path;

        if (pathIndex > 0)
        {
            if (path.Length < 2)
            {
                path = "";
            }
            else
            {
                path = path.Substring(1);
            }
        }

        // A node with no leaf, no token and one child decides nothing. It contributes its own
        // characters and hands the rest along, and the tree makes a great many of them: every
        // collapsed prefix is wrapped in a node holding the character that led to it, and where a
        // switch dispatched on that character the child is entered past it with nothing left to
        // test. 292 of the 1,049 methods in a 504-route table were a call and a return.
        //
        // Folding the chain into this method does two things at once. It removes those frames, and
        // it concatenates the paths, so the root's "/" and its only child's "api/v1/" become one
        // "/api/v1/" - one span comparison rather than two comparisons and a call between them.
        //
        // Every node absorbed has nothing else to emit by the condition that absorbed it, so only
        // the node the walk ends on contributes leaves, children and tokens below.
        var node = routeNode;

        while (
            node.LeafNodes.Count == 0 && node.WildCardNodes.Count == 0 && node.ChildNodes.Count == 1
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            node = node.ChildNodes[0];
            path += node.Path;
        }

        var routeMethodName = GetRouteMethodName(routingClass, path);

        var testMethod = routingClass.AddMethod(routeMethodName);
        testMethod.SetReturnType(KnownTypes.Web.RequestHandlerInfo.MakeNullable());

        var span = testMethod.AddParameter(typeof(ReadOnlySpan<char>), "charSpan");
        var index = testMethod.AddParameter(typeof(int), "index");
        var methodString = testMethod.AddParameter(typeof(string), "methodString");

        AddPathTokensParameter(testMethod);

        var handler = testMethod
            .Assign(Null())
            .ToLocal(KnownTypes.Web.RequestHandlerInfo.MakeNullable(), "handlerInfo");

        BaseBlockDefinition block = testMethod;

        if (!string.IsNullOrEmpty(path))
        {
            // The folded path, not routeNode's own: the characters tested here are every character
            // the walk above absorbed, and index advances by exactly that many.
            var pathIfStatement = CreatePathIfStatement(span, path, cancellationToken);

            block = testMethod.If(And(pathIfStatement));

            block.AddIndentedStatement("index += " + path.Length);
        }

        if (node.LeafNodes.Count > 0)
        {
            ProcessLeafNodes(
                routingClass,
                node,
                block,
                span,
                index,
                methodString,
                cancellationToken
            );
        }

        if (node.ChildNodes.Count > 0)
        {
            ProcessChildNodes(
                routingClass,
                node,
                block,
                span,
                index,
                methodString,
                handler,
                cancellationToken
            );
        }

        if (node.WildCardNodes.Count > 0)
        {
            ProcessWildCardNodes(
                routingClass,
                node,
                block,
                span,
                index,
                methodString,
                handler,
                cancellationToken
            );
        }

        testMethod.Return(handler);

        return routeMethodName;
    }

    private static void ProcessChildNodes(
        ClassDefinition routingClass,
        RouteTreeNode<RequestHandlerModel> routeNode,
        BaseBlockDefinition block,
        ParameterDefinition span,
        IOutputComponent index,
        ParameterDefinition methodString,
        InstanceDefinition handler,
        CancellationToken cancellationToken
    )
    {
        var childMethod = "";

        if (routeNode.ChildNodes.Count == 1)
        {
            childMethod = WriteRouteNode(
                routingClass,
                routeNode.ChildNodes.First(),
                0,
                cancellationToken
            );
        }
        else
        {
            childMethod = WriteSwitchChildNode(routingClass, routeNode, cancellationToken);
        }

        block
            .Assign(Invoke(childMethod, span, index, methodString, PathTokensArgument))
            .To(handler);
    }

    private static string WriteSwitchChildNode(
        ClassDefinition routingClass,
        RouteTreeNode<RequestHandlerModel> routeNode,
        CancellationToken cancellationToken
    )
    {
        var switchMethodName = GetRouteMethodName(routingClass, routeNode.Path, "CaseStatement");

        var switchMethod = routingClass.AddMethod(switchMethodName);
        switchMethod.SetReturnType(KnownTypes.Web.RequestHandlerInfo.MakeNullable());
        var span = switchMethod.AddParameter(typeof(ReadOnlySpan<char>), "charSpan");
        var index = switchMethod.AddParameter(typeof(int), "index");
        var methodString = switchMethod.AddParameter(typeof(string), "methodString");

        AddPathTokensParameter(switchMethod);

        var ifStatement = switchMethod.If("charSpan.Length > index");

        var switchStatement = ifStatement.Switch("charSpan[index]");

        foreach (var childNode in routeNode.ChildNodes)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var character = childNode.Path.First();

            // A second label only where the module asked for case-insensitive matching. It used to
            // be unconditional, which is half of what made every request compare each character
            // twice.
            if (_caseInsensitive)
            {
                var upperChar = char.ToUpperInvariant(character);

                if (upperChar != character)
                {
                    switchStatement.AddCase($"'{upperChar}'");
                }
            }

            var caseStatement = switchStatement.AddCase($"'{character}'");

            var newMethodName = WriteRouteNode(routingClass, childNode, 1, cancellationToken);

            var invoke = Invoke(newMethodName, span, "index + 1", methodString, PathTokensArgument);

            caseStatement.Return(invoke);
        }

        switchMethod.Return(Null());

        return switchMethodName;
    }

    private static void ProcessWildCardNodes(
        ClassDefinition routingClass,
        RouteTreeNode<RequestHandlerModel> routeNode,
        BaseBlockDefinition block,
        ParameterDefinition span,
        IOutputComponent index,
        ParameterDefinition methodString,
        InstanceDefinition handler,
        CancellationToken cancellationToken
    )
    {
        var ifBlock = block.If("handlerInfo == null");

        var wildCardMethod = WriteWildCardMethod(routingClass, routeNode, cancellationToken);

        var invoke = Invoke(wildCardMethod, span, index, methodString, PathTokensArgument);

        ifBlock.Assign(invoke).To(handler);
    }

    private static string WriteWildCardMethod(
        ClassDefinition routingClass,
        RouteTreeNode<RequestHandlerModel> routeNode,
        CancellationToken cancellationToken
    )
    {
        var methodName = GetRouteMethodName(routingClass, routeNode.Path, "WildCard");

        var wildCardMethod = routingClass.AddMethod(methodName);

        wildCardMethod.SetReturnType(KnownTypes.Web.RequestHandlerInfo.MakeNullable());
        var span = wildCardMethod.AddParameter(typeof(ReadOnlySpan<char>), "charSpan");
        var index = wildCardMethod.AddParameter(typeof(int), "index");
        var methodString = wildCardMethod.AddParameter(typeof(string), "methodString");

        AddPathTokensParameter(wildCardMethod);

        var handler = wildCardMethod
            .Assign(Null())
            .ToLocal(KnownTypes.Web.RequestHandlerInfo.MakeNullable(), "handlerInfo");

        var orderedList = routeNode.WildCardNodes.OrderByDescending(n => n.Path).ToList();

        for (var i = 0; i < orderedList.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var wildCardNode = orderedList[i];
            BaseBlockDefinition currentBlock = wildCardMethod;

            if (i > 0)
            {
                currentBlock = wildCardMethod.If("handlerInfo == null");
            }

            var matchWildCardMethod = WriteWildCardMatchMethod(
                routingClass,
                wildCardNode,
                cancellationToken
            );

            currentBlock
                .Assign(Invoke(matchWildCardMethod, span, index, methodString, PathTokensArgument))
                .To(handler);
        }

        wildCardMethod.Return(handler);

        return methodName;
    }

    private static string WriteWildCardMatchMethod(
        ClassDefinition routingClass,
        RouteTreeNode<RequestHandlerModel> wildCardNode,
        CancellationToken cancellationToken
    )
    {
        var methodName = GetRouteMethodName(routingClass, wildCardNode.Path, "WildCardMatch");

        var wildCardMethod = routingClass.AddMethod(methodName);

        wildCardMethod.SetReturnType(KnownTypes.Web.RequestHandlerInfo.MakeNullable());
        var span = wildCardMethod.AddParameter(typeof(ReadOnlySpan<char>), "charSpan");
        var index = wildCardMethod.AddParameter(typeof(int), "index");
        var methodString = wildCardMethod.AddParameter(typeof(string), "methodString");

        AddPathTokensParameter(wildCardMethod);

        // Once, for either kind of continuation. GenerateWildCardChildMatch emits the scan and
        // handles ChildNodes and WildCardNodes inside it, so calling it per kind emitted the whole
        // thing twice for a node that has both: two declarations of the same local, and a second
        // AddField for a handler field that already existed. The generator threw there, and a
        // generator that throws produces no source at all, so the project lost every generated
        // file it had rather than just this route.
        //
        // /probe/{id}/events beside /probe/{id}/{sub} is all it takes.
        if (wildCardNode.ChildNodes.Count > 0 || wildCardNode.WildCardNodes.Count > 0)
        {
            GenerateWildCardChildMatch(
                routingClass,
                wildCardNode,
                wildCardMethod,
                methodString,
                span,
                index,
                cancellationToken
            );
        }

        GenerateWildCardLeafNode(
            routingClass,
            wildCardNode,
            wildCardMethod,
            methodString,
            span,
            index
        );

        return methodName;
    }

    private static void GenerateWildCardChildMatch(
        ClassDefinition routingClass,
        RouteTreeNode<RequestHandlerModel> wildCardNode,
        MethodDefinition wildCardMethod,
        ParameterDefinition methodString,
        ParameterDefinition span,
        ParameterDefinition index,
        CancellationToken cancellationToken
    )
    {
        var handlerInfo = wildCardMethod
            .Assign(StaticCast(KnownTypes.Web.RequestHandlerInfo.MakeNullable(), Null()))
            .ToVar("handlerInfo");

        // The scan looks for this node's separator and, when the rest of the route does not match
        // from there, tries the next occurrence. The retry is what resolves /files/{name}.{ext}
        // against "a.b.json": the first '.' leaves "b.json", which is not "json", so it takes the
        // second.
        //
        // Unbounded it also crosses '/', which for {name} is never right - a segment ends at the
        // first separator, and no later one makes a deeper path a legitimate match. It is why
        // /files/{name}/download used to answer /files/a/b/c/download with name = "a/b/c".
        // Bounding the scan to the current segment keeps the '.' case and removes the '/' case:
        // where the separator is '/' the limit is one past the first, so exactly one boundary is
        // tried, which is all there ever was to try.
        //
        // {*name} is unbounded, because taking the rest of the path is the whole point of it.
        //
        // Bounded is also less work: one vectorised IndexOf replaces walking the rest of the path a
        // character at a time whenever the match fails.
        IOutputComponent whileLimit = span.Property("Length");

        // Where the continuation is '/', the boundary is not searched for at all: IndexOf has
        // already found it. The scan used to start at index and walk to it one character at a
        // time, and every step before the last failed on the same comparison - there is no '/'
        // between index and the first '/' by definition. A 36 character identifier cost 36
        // iterations to reach a position already in a local.
        //
        // A continuation that starts with anything else still scans, because a later occurrence of
        // it can be the match: that is the /files/{name}.{ext} case above.
        var boundaryIsKnown =
            !wildCardNode.WildCardIsCatchAll
            && wildCardNode.Path.StartsWith("/", StringComparison.Ordinal);

        IOutputComponent scanStart = index;

        if (!wildCardNode.WildCardIsCatchAll)
        {
            wildCardMethod
                .Assign(CodeOutputComponent.Get($"{span.Name}.Slice({index.Name}).IndexOf('/')"))
                .ToVar("segmentEnd");

            wildCardMethod
                .Assign(
                    CodeOutputComponent.Get(
                        $"segmentEnd < 0 ? {span.Name}.Length : {index.Name} + segmentEnd + 1"
                    )
                )
                .ToVar("segmentLimit");

            whileLimit = CodeOutputComponent.Get("segmentLimit");

            if (boundaryIsKnown)
            {
                // No '/' left means no match here at all, and segmentLimit is the span's length in
                // that case, so starting there ends the loop before its first test rather than
                // needing a return the leaf block below would skip.
                scanStart = CodeOutputComponent.Get(
                    $"segmentEnd < 0 ? segmentLimit : {index.Name} + segmentEnd"
                );
            }
        }

        var currentIndex = wildCardMethod.Assign(scanStart).ToVar("currentIndex");

        var whileBlock = wildCardMethod.While(LessThan(currentIndex, whileLimit));

        var pathCheck = CreatePathIfStatement(
            span,
            wildCardNode.Path,
            cancellationToken,
            currentIndex.Name
        );

        // The token has to have consumed something. Without this the scan accepts a boundary at the
        // position it started from, which is what let //items match /{id}/items with id bound to ""
        // - the same defect the terminal case had at the end of a path. First in the conjunction
        // because it is an integer compare and the rest is character work.
        pathCheck = new[]
        {
            (IOutputComponent)CodeOutputComponent.Get($"{currentIndex.Name} > {index.Name}"),
        }
            .Concat(pathCheck)
            .ToList();

        // The constraint is part of whether the token matched, not something checked afterwards:
        // failing it has to leave the scan free to try the next boundary, exactly as a literal
        // mismatch does.
        var constraintCheck = ConstraintTest(
            wildCardNode,
            $"{span.Name}.Slice({index.Name}, {currentIndex.Name} - {index.Name})"
        );

        if (constraintCheck != null)
        {
            pathCheck = pathCheck.Concat(new[] { constraintCheck }).ToList();
        }

        var ifStatement = whileBlock.If(And(pathCheck));

        var currentPlusOne = Add(currentIndex, 1);

        if (wildCardNode.ChildNodes.Count > 0)
        {
            ProcessChildNodes(
                routingClass,
                wildCardNode,
                ifStatement,
                span,
                currentPlusOne,
                methodString,
                handlerInfo,
                cancellationToken
            );
        }

        if (wildCardNode.WildCardNodes.Count > 0)
        {
            ProcessWildCardNodes(
                routingClass,
                wildCardNode,
                ifStatement,
                span,
                currentPlusOne,
                methodString,
                handlerInfo,
                cancellationToken
            );
        }

        var matchIfHandlerBlock = ifStatement.If(NotEquals(handlerInfo, Null()));

        // Only a real match has somewhere to put the value. A path that matched under another verb
        // comes back as a RequestHandlerInfo too - non-null, with a null Handler - and no leaf
        // assigned the destination on the way down, so it is still the empty collection and writing
        // a token into it throws IndexOutOfRangeException, taking down a request that was on its
        // way to an ordinary 405.
        var realMatchBlock = matchIfHandlerBlock.If(
            NotEquals(handlerInfo.Property("Handler"), Null())
        );

        // The value is positional. Its name belongs to whichever route matched, which is
        // only known further down, so the collection was created with that route's names.
        realMatchBlock.AddIndentedStatement(
            PathTokens.Invoke(
                "SetValue",
                wildCardNode.WildCardDepth - 1,
                span.Invoke("Slice", index, Subtract(currentIndex, index)).Invoke("ToString")
            )
        );

        matchIfHandlerBlock.Return(handlerInfo);

        whileBlock.AddIndentedStatement(Increment(currentIndex));
    }

    private static void GenerateWildCardLeafNode(
        ClassDefinition routingClass,
        RouteTreeNode<RequestHandlerModel> wildCardNode,
        MethodDefinition wildCardMethod,
        ParameterDefinition methodString,
        ParameterDefinition span,
        ParameterDefinition index
    )
    {
        if (wildCardNode.LeafNodes.Count > 0)
        {
            // A token that ends the route takes the rest of the path as its value. For {name} that
            // has to stop at the first separator, or the route matches paths deeper than it
            // declares: /users/{id} answered /users/42/anything/at/all with id = "42/anything/at/
            // all", and no route could be written that matched exactly one segment.
            //
            // {*name} is the form that does want the remainder, so it keeps the old behaviour.
            //
            // Read across the leaves rather than from one: they are the routes ending here, and a
            // node carrying both forms is a duplicate route either way. Permissive, so the
            // catch-all stays reachable - see RouteTreeNode.WildCardIsCatchAll.
            var catchAll = wildCardNode.LeafNodes.Any(leaf =>
                RouteTokens.IsCatchAll(leaf.WildCardTokens, wildCardNode.WildCardDepth)
            );

            // A token names at least one character. Nothing is left to name when the path ended on
            // the separator, so /collection/ is not a match for /collection/{id}. It used to bind
            // id to "" and come back 400 from the binder, which tells a client it addressed a real
            // endpoint incorrectly about a URL that addresses no endpoint at all. 404 is the
            // truthful answer, and it is what the routing guide's own rule implies: a token matches
            // exactly one segment, and the empty string after a trailing slash is not one.
            //
            // Catch-alls included. {*name} means the rest of the path, and /assets/ has no rest.
            wildCardMethod.If($"{span.Name}.Length <= {index.Name}").Return(Null());

            if (!catchAll)
            {
                wildCardMethod
                    .If($"{span.Name}.Slice({index.Name}).IndexOf('/') >= 0")
                    .Return(Null());
            }

            // A value that fails the constraint is not a match at all, so the answer is null rather
            // than a 405: there is no resource at that URL, which is the whole point of writing
            // {id:int} instead of letting the binder answer 400.
            var constraintTest = ConstraintTest(
                wildCardNode,
                $"{span.Name}.Slice({index.Name})",
                negate: true
            );

            if (constraintTest != null)
            {
                wildCardMethod.If(constraintTest).Return(Null());
            }

            var switchBlock = wildCardMethod.Switch(methodString);

            foreach (var leafNode in wildCardNode.LeafNodes)
            {
                if (RouteMethods.AddsHeadFallThrough(wildCardNode.LeafNodes, leafNode))
                {
                    switchBlock.AddCase(QuoteString(RouteMethods.Head));
                }

                var caseStatement = switchBlock.AddCase(QuoteString(leafNode.Method));

                // The leaf is the only node that knows how many tokens the matched route has and
                // what they are called, so it builds the collection whole and the wildcards above
                // it write their positions into it as the match unwinds. This one already holds
                // the last token's value: the rest of the path is it.
                caseStatement
                    .Assign(
                        New(
                            KnownTypes.Requests.PathTokenCollection,
                            PathTokenNamesField(routingClass, leafNode),
                            span.Invoke("Slice", index).Invoke("ToString")
                        )
                    )
                    .To(PathTokensParameter);

                caseStatement.Return(CachedInfo(routingClass, leafNode));
            }

            switchBlock.AddDefault().Return(MethodNotAllowed(routingClass, wildCardNode.LeafNodes));
        }
        else
        {
            wildCardMethod.Return(Null());
        }
    }

    private static void ProcessLeafNodes(
        ClassDefinition routingClass,
        RouteTreeNode<RequestHandlerModel> routeNode,
        BaseBlockDefinition block,
        ParameterDefinition span,
        ParameterDefinition index,
        ParameterDefinition methodString,
        CancellationToken cancellationToken
    )
    {
        var ifLengthMatch = block.If("charSpan.Length == index");

        var switchStatement = ifLengthMatch.Switch(methodString);

        foreach (var leafNode in routeNode.LeafNodes)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (RouteMethods.AddsHeadFallThrough(routeNode.LeafNodes, leafNode))
            {
                switchStatement.AddCase(QuoteString(RouteMethods.Head));
            }

            var caseStatement = switchStatement.AddCase(QuoteString(leafNode.Method));

            // A route whose last segment is a literal binds no value here, but the wildcards above
            // it do, and they write positionally into a collection this leaf sizes and names.
            if (routeNode.WildCardDepth > 0)
            {
                caseStatement
                    .Assign(
                        New(
                            KnownTypes.Requests.PathTokenCollection,
                            PathTokenNamesField(routingClass, leafNode)
                        )
                    )
                    .To(PathTokensParameter);
            }

            caseStatement.Return(CachedInfo(routingClass, leafNode));
        }

        switchStatement.AddDefault().Return(MethodNotAllowed(routingClass, routeNode.LeafNodes));
    }

    /// <summary>
    /// The record this leaf answers with, built on the first request that reaches it and held in a
    /// field.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Nothing in it is per request. The handler is a singleton the table builds once, and the verb
    /// set is fixed at compile time; the token values that used to be in it are written into the
    /// request instead. So a route with a token in it reuses its record exactly as a literal route
    /// already did, and the leaf collapses to a field read.
    /// </para>
    /// <para>
    /// <b>Published with a compare-exchange, so once really is once.</b> Requests that arrive
    /// together before the field is set each build a handler, and with <c>??=</c> each used its own,
    /// with its own filter chain. A filter that holds state across requests then held it once per
    /// request of the burst: <c>[CacheResponse(CoalesceMisses = true)]</c> ran the handler for each
    /// of five concurrent first requests. The exchange keeps the first record stored, and every
    /// request of the burst answers with that one.
    /// </para>
    /// </remarks>
    private static IOutputComponent CachedInfo(
        ClassDefinition routingClass,
        RouteTreeLeafNode<RequestHandlerModel> leafNode
    ) => CachedInfo(routingClass, leafNode.Value.InvokeHandlerType, NewHandler(leafNode));

    /// <remarks>
    /// The field is looked up before it is added, because one handler can answer at more than one
    /// leaf - the same method under two verbs, or a route reachable both literally and through a
    /// token - and <c>AddField</c> throws on a name it already has. A generator that throws emits
    /// nothing at all, so the project loses every generated file rather than one route.
    /// </remarks>
    private static IOutputComponent CachedInfo(
        ClassDefinition routingClass,
        ITypeDefinition handlerType,
        IOutputComponent newHandler
    )
    {
        var fieldName = "_info" + handlerType.Name;

        var infoField =
            routingClass.Fields.FirstOrDefault(field => field.Name == fieldName)
            ?? routingClass.AddField(KnownTypes.Web.RequestHandlerInfo.MakeNullable(), fieldName);

        var published = Invoke(
            typeof(System.Threading.Interlocked),
            "CompareExchange",
            CodeOutputComponent.Get("ref " + fieldName),
            New(KnownTypes.Web.RequestHandlerInfo, newHandler),
            Null()
        );

        // The exchange answers null when it stored this record, so the field is read once more.
        var stored = NullCoalesce(published, infoField.Instance);
        var cachedInfo = NullCoalesce(infoField.Instance, stored);

        stored.PrintParentheses = false;
        cachedInfo.PrintParentheses = false;

        return cachedInfo;
    }

    /// <summary>
    /// The result for a path this leaf matched under a verb it does not answer.
    /// </summary>
    /// <remarks>
    /// A static field per distinct verb set: it carries no per-request state - no handler, and no
    /// token values - so rebuilding one per rejected request would allocate for the case least
    /// worth allocating for. Shared across leaves that allow the same verbs, which most of an
    /// application's do.
    /// </remarks>
    private static IOutputComponent MethodNotAllowed<T>(
        ClassDefinition routingClass,
        IReadOnlyList<RouteTreeLeafNode<T>> leaves
    )
    {
        var allow = RouteMethods.Allow(leaves);
        var fieldName = "_methodNotAllowed" + allow.Replace(", ", "");

        var existing = routingClass.Fields.FirstOrDefault(field => field.Name == fieldName);

        if (existing != null)
        {
            return existing.Instance;
        }

        var newField = routingClass.AddField(KnownTypes.Web.RequestHandlerInfo, fieldName);

        newField.Modifiers |=
            ComponentModifier.Private | ComponentModifier.Static | ComponentModifier.Readonly;
        newField.InitializeValue = new CodeOutputComponent(
            "global::Hardened.Web.Runtime.Handlers.RequestHandlerInfo.MethodNotAllowed(\""
                + allow
                + "\")"
        );

        return newField.Instance;
    }

    /// <summary>
    /// The call that tests this node's constraint against <paramref name="value"/>, or null when
    /// the token declares none.
    /// </summary>
    private static IOutputComponent? ConstraintTest<T>(
        RouteTreeNode<T> node,
        string value,
        bool negate = false
    )
    {
        var constraint = node.WildCardConstraint;

        if (string.IsNullOrEmpty(constraint))
        {
            return null;
        }

        var terms = RouteConstraintFacts.Terms(constraint!);

        if (terms == null)
        {
            return null;
        }

        // A chain is a conjunction, short-circuiting left to right, so the narrower term is written
        // first and the wider ones never run on a value the first has already rejected.
        var calls = new List<string>();

        foreach (var term in terms)
        {
            var test = RouteConstraintFacts.Call(term) ?? Custom(term.Name);

            // Null only for a name no built-in and no [RouteConstraint] declares, or one used at an
            // arity it does not have - both already reported by RouteTokenDiagnostics. Emitting a
            // call to nothing would bury that under a CS0103.
            if (test == null)
            {
                return null;
            }

            calls.Add(test + "(" + value + Arguments(term) + ")");
        }

        if (calls.Count == 0)
        {
            return null;
        }

        var conjunction = string.Join(" && ", calls);

        // Parentheses only where they change the meaning: !A && B negates the first term alone, and
        // a bare conjunction joined into a larger one binds wrong. A single term needs neither, and
        // the single term is the overwhelmingly common route - so the generated code stays the shape
        // it was before chains existed.
        if (calls.Count == 1)
        {
            return CodeOutputComponent.Get((negate ? "!" : "") + conjunction);
        }

        return CodeOutputComponent.Get((negate ? "!" : "") + "(" + conjunction + ")");
    }

    /// <summary>The literal arguments a term carries, ready to append after the span.</summary>
    private static string Arguments(RouteConstraintFacts.Term term)
    {
        if (term.Arguments.Count == 0)
        {
            return "";
        }

        var builder = new StringBuilder();

        foreach (var argument in term.Arguments)
        {
            builder.Append(", ").Append(argument.ToString(CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }

    /// <summary>
    /// The call a <c>[RouteConstraint]</c> declares for this name, or null.
    /// </summary>
    /// <remarks>
    /// A declaration with the wrong signature is skipped rather than called: emitting a call to a
    /// method that is not a <c>static bool(ReadOnlySpan&lt;char&gt;)</c> would bury the diagnostic
    /// that says so under a compiler error in generated code.
    /// </remarks>
    private static string? Custom(string constraint)
    {
        if (_constraints == null)
        {
            return null;
        }

        foreach (var declared in _constraints)
        {
            if (
                declared.SignatureIsValid
                && string.Equals(declared.Name, constraint, StringComparison.Ordinal)
            )
            {
                return declared.Call;
            }
        }

        return null;
    }

    /// <summary>
    /// The test that <paramref name="routeNodePath"/> is at <paramref name="indexName"/>, as a
    /// conjunction the caller joins with <c>&amp;&amp;</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A literal of two characters or more is compared whole. This used to be one <c>==</c> per
    /// character, which the JIT does not fold: for the seven characters of <c>inding/</c> it
    /// emitted seven loads, seven compares, seven branches and seven bounds checks that the length
    /// guard did not eliminate. The same test as a span comparison is two loads and no branches,
    /// and stays that shape as the literal grows, which matters because a node's path is a whole
    /// collapsed prefix - <c>preferences/summary/daily</c> is one node, and was twenty-five
    /// compares.
    /// </para>
    /// <para>
    /// The length guard has to stay and has to come first: <c>Slice</c> throws where an index
    /// comparison would have returned false.
    /// </para>
    /// <para>
    /// A single character keeps the direct comparison. Slicing to compare one character is more
    /// work than comparing it.
    /// </para>
    /// </remarks>
    private static IReadOnlyList<IOutputComponent> CreatePathIfStatement(
        ParameterDefinition span,
        string routeNodePath,
        CancellationToken cancellationToken,
        string indexName = "index"
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var returnList = new List<IOutputComponent>
        {
            GreaterThanOrEquals(span.Property("Length"), indexName + " + " + routeNodePath.Length),
        };

        if (routeNodePath.Length <= 1)
        {
            if (routeNodePath.Length == 1)
            {
                returnList.Add(SingleCharacterTest(span, indexName, routeNodePath[0]));
            }

            return returnList;
        }

        var slice = $"{span.Name}.Slice({indexName}, {routeNodePath.Length})";
        var literal = QuoteString(routeNodePath);

        // OrdinalIgnoreCase rather than a second comparison per character. It is vectorised for
        // ASCII, and the pair of comparisons the character loop emitted was the other half of what
        // made a case-insensitive table cost noticeably more than a case-sensitive one.
        returnList.Add(
            CodeOutputComponent.Get(
                _caseInsensitive
                    ? $"global::System.MemoryExtensions.Equals({slice}, {literal}, "
                        + "global::System.StringComparison.OrdinalIgnoreCase)"
                    : $"{slice}.SequenceEqual({literal})"
            )
        );

        return returnList;
    }

    /// <summary>
    /// One character at <paramref name="indexName"/>, matched in both cases where the table is
    /// case-insensitive and the character has a distinct upper case form.
    /// </summary>
    private static IOutputComponent SingleCharacterTest(
        ParameterDefinition span,
        string indexName,
        char pathChar
    )
    {
        var test = EqualsStatement($"{span.Name}[{indexName} + 0]", "'" + pathChar + "'");

        if (!_caseInsensitive)
        {
            return test;
        }

        var upperChar = char.ToUpperInvariant(pathChar);

        if (upperChar == pathChar)
        {
            return test;
        }

        return Or(test, EqualsStatement($"{span.Name}[{indexName} + 0]", "'" + upperChar + "'"));
    }

    private static string GetRouteMethodName(
        ClassDefinition routingClass,
        string path,
        string? postfix = null
    )
    {
        if (string.IsNullOrEmpty(path))
        {
            path = "NoPath";
        }

        var baseName = IdentifierCharacters(
            "TestPath_"
                + path.Replace("/", "Slash")
                    .Replace("-", "Dash")
                    .Replace(".", "Period")
                    .Replace("%", "Per")
        );

        var testMethodName = baseName + postfix;
        var count = 1;
        while (routingClass.Methods.Any(m => m.Name == testMethodName))
        {
            testMethodName = baseName + (++count);
        }

        return testMethodName;
    }

    /// <summary>
    /// <paramref name="name"/> with every character that cannot appear in a C# identifier replaced
    /// by <c>_</c>.
    /// </summary>
    /// <remarks>
    /// A route literal can hold a space or any other character a client percent-encodes, and the
    /// literal is part of the method's name. A name that is already valid is returned unchanged.
    /// </remarks>
    private static string IdentifierCharacters(string name)
    {
        if (name.All(c => char.IsLetterOrDigit(c) || c == '_'))
        {
            return name;
        }

        var characters = name.ToCharArray();

        for (var i = 0; i < characters.Length; i++)
        {
            if (!char.IsLetterOrDigit(characters[i]) && characters[i] != '_')
            {
                characters[i] = '_';
            }
        }

        return new string(characters);
    }

    private static RouteTreeNode<RequestHandlerModel> GetRoutingNodes(
        EntryPointSelector.Model appModel,
        IReadOnlyList<RequestHandlerModel> endPointModels,
        CancellationToken cancellationToken
    )
    {
        var generator = new RouteTreeGenerator<RequestHandlerModel>(cancellationToken);

        var basePath = GetBasePath(appModel);

        return generator.GenerateTree(
            endPointModels
                .Select(m => new RouteTreeGenerator<RequestHandlerModel>.Entry(
                    RoutePath.Combine(basePath, m.Name.Path),
                    m.Name.Method,
                    m,
                    _caseInsensitive
                ))
                .ToList()
        );
    }

    /// <summary>
    /// Whether the entry point asked for case-insensitive matching, which every application used to
    /// get whether it wanted it or not.
    /// </summary>
    public static bool IsCaseInsensitive(EntryPointSelector.Model appModel) =>
        appModel.AttributeModels != null
        && appModel.AttributeModels.Any(model =>
            model.TypeDefinition.Name.StartsWith("CaseInsensitiveRoutes", StringComparison.Ordinal)
        );

    /// <summary>
    /// Constructs the handler, telling it the path it is being routed at.
    /// </summary>
    /// <remarks>
    /// The path is composed here, with the same <see cref="RoutePath.Combine"/> that built the
    /// route tree, rather than at run time from the two parts - so there is no second
    /// implementation of the base-path rules to drift from this one. The argument is omitted
    /// entirely when the entry point declares no base path, which keeps the generated table
    /// unchanged for every application that has none.
    /// </remarks>
    private static IOutputComponent NewHandler(RouteTreeLeafNode<RequestHandlerModel> leafNode)
    {
        if (string.IsNullOrEmpty(_basePath))
        {
            return New(leafNode.Value.InvokeHandlerType, "_rootServiceProvider");
        }

        return New(
            leafNode.Value.InvokeHandlerType,
            "_rootServiceProvider",
            QuoteString(RoutePath.Combine(_basePath, leafNode.Value.Name.Path))
        );
    }

    public static string GetBasePath(EntryPointSelector.Model appModel)
    {
        if (appModel.AttributeModels != null)
        {
            var basePathAttribute = appModel.AttributeModels.FirstOrDefault(model =>
                model.TypeDefinition.Name.StartsWith("BasePath")
            );

            if (basePathAttribute != null)
            {
                var basePath = basePathAttribute.Arguments.Split(',').First();

                return basePath.Trim('"');
            }
        }

        return "";
    }

    /// <summary>
    /// Emits a static readonly array of the route's path token names and returns a reference
    /// to it. The names are compile-time constants belonging to the route, so one shared
    /// array serves every request rather than allocating a PathToken per token per request.
    /// </summary>
    private static IOutputComponent PathTokenNamesField(
        ClassDefinition routingClass,
        RouteTreeLeafNode<RequestHandlerModel> leafNode
    )
    {
        var fieldName = "_pathTokenNames" + leafNode.Value.InvokeHandlerType.Name;

        var existing = routingClass.Fields.FirstOrDefault(f => f.Name == fieldName);

        if (existing != null)
        {
            return existing.Instance;
        }

        var field = routingClass.AddField(typeof(string).MakeArrayType(), fieldName);

        field.Modifiers |=
            ComponentModifier.Private | ComponentModifier.Static | ComponentModifier.Readonly;

        // Without the marker: {*path} binds to a parameter called path. The asterisk says how much
        // of the path to take, not what to call it.
        var names = string.Join(
            ", ",
            leafNode.WildCardTokens.Select(t => "\"" + RouteTokens.Name(t) + "\"")
        );

        field.InitializeValue = new CodeOutputComponent("new string[] { " + names + " }");

        return field.Instance;
    }
}
