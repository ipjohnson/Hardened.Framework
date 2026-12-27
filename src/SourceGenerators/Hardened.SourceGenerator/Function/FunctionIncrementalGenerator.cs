using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using CSharpAuthor;
using Hardened.SourceGenerator.Models.Request;
using Hardened.SourceGenerator.Requests;
using Hardened.SourceGenerator.Shared;
using Hardened.SourceGenerator.Validation;
using Hardened.SourceGenerator.Web;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static CSharpAuthor.SyntaxHelpers;

namespace Hardened.SourceGenerator.Function;

public static class FunctionIncrementalGenerator
{
    public static void Setup(
        IncrementalGeneratorInitializationContext initializationContext,
        IncrementalValuesProvider<EntryPointSelector.Model> entryPointProvider
    )
    {
        // [HardenedFunction] plus every trigger attribute. A trigger is a handler declaration as
        // much as [HardenedFunction] is - it names a route and a scheme - so it goes through the
        // same model, invoker and registration as the rest rather than a parallel pipeline.
        var selectors = TriggerModuleGenerator
            .Triggers.Where(trigger => trigger.IsFunctionHandler)
            .Select(trigger => new SyntaxSelector<MethodDeclarationSyntax>(trigger.Type))
            .ToArray();

        bool MethodSelector(SyntaxNode node, CancellationToken token) =>
            selectors.Any(selector => selector.Where(node, token));
        var modelGenerator = new FunctionModelGenerator();

        // See WebIncrementalGenerator: validation builds the model and attaches its own filter, so
        // a [HardenedFunction] whose payload type carries constraints validates without the author
        // writing anything.
        var modelProvider = HandlerValidationGenerator.Setup(
            initializationContext,
            modelGenerator,
            MethodSelector
        );

        // Invoker stage - generate invoker classes (one per handler)
        initializationContext.RegisterSourceOutput(
            modelProvider,
            SourceGeneratorWrapper.Wrap<RequestHandlerModel>(GenerateInvokerSource)
        );

        // Registration stage - generate FunctionHandlerProvider + DI
        var collection = modelProvider.Collect();

        var combined = entryPointProvider.Combine(collection).WithComparer(new CombinedComparer());
        initializationContext.RegisterSourceOutput(
            combined,
            SourceGeneratorWrapper.Wrap<(
                EntryPointSelector.Model Left,
                ImmutableArray<RequestHandlerModel> Right
            )>(GenerateFunctionHandlerProvider)
        );
    }

    private static void GenerateInvokerSource(
        SourceProductionContext context,
        RequestHandlerModel model
    )
    {
        context.CancellationToken.ThrowIfCancellationRequested();

        // A parameter whose type does not resolve cannot be bound, so this handler is skipped and
        // the reason reported. Reported here rather than in the provider because this stage runs
        // once per handler; the provider sees them all and would report each repeatedly. The same
        // arrangement the web generator has had since 2026-08-12.
        if (model.ReportIfUnresolved(context))
        {
            return;
        }

        var csharpFile = new CSharpFileDefinition(model.InvokeHandlerType.Namespace);

        InvokeClassGenerator.GenerateInvokeClass(model, csharpFile, context.CancellationToken);

        var outputContext = new OutputContext(
            new OutputContextOptions { TypeOutputMode = TypeOutputMode.Global }
        );

        csharpFile.WriteOutput(outputContext);

        // The scheme is part of the name because it is part of the route. Without it a queue and a
        // topic of the same name produced one file name twice, the generator threw on a duplicate
        // hint name, and every handler in the project vanished behind a message that mentioned
        // neither queues nor topics.
        //
        // Trimmed rather than rewritten beyond that: a hint name may not begin with a separator,
        // but an interior slash is legal and is kept - [HardenedFunction] has always put the
        // function name in the file name verbatim, "orders/received" included.
        context.AddSource(
            model.Name.Method + "." + model.Name.Path.Trim('/') + ".FunctionHandler.cs",
            GeneratedSource.Header(outputContext.Output())
        );
    }

    private static void GenerateFunctionHandlerProvider(
        SourceProductionContext context,
        (EntryPointSelector.Model Left, ImmutableArray<RequestHandlerModel> Right) models
    )
    {
        context.CancellationToken.ThrowIfCancellationRequested();

        var appModel = models.Left;

        // The handlers that were emitted, and only those. Naming one that was skipped puts a type
        // that does not exist in the provider and in the dependency registration, so the author is
        // told their generated code is missing rather than that their parameter does not bind.
        var requestHandlers = models
            .Right.Where(handler => !handler.CannotBeEmitted())
            .ToImmutableArray();

        var csharpFile = new CSharpFileDefinition(appModel.EntryPointType.Namespace);

        // AddSingleton/AddTransient are extension methods, and an extension method is reachable
        // only through a using of its namespace - global:: cannot name one.
        csharpFile.AddUsingNamespace(KnownTypes.Namespace.Microsoft.Extensions.DependencyInjection);

        var appClass = csharpFile.AddClass(appModel.EntryPointType.Name);
        appClass.Modifiers = ComponentModifier.Public | ComponentModifier.Partial;

        CreateFunctionHandlerProviderClass(requestHandlers, appClass, context.CancellationToken);

        // The same vocabulary the web generator gives an enum, so a message that shares an enum
        // with an API carries the value the API's document publishes. Without it a function read
        // only the ordinal, and a publisher writing the string had every message refused.
        var enums = EnumVocabularies.Collect(requestHandlers);

        SetupDiForFunctionHandlers(
            requestHandlers,
            appClass,
            appModel.EntryPointType,
            enums,
            context.CancellationToken
        );

        var output = new OutputContext(
            new OutputContextOptions { TypeOutputMode = TypeOutputMode.Global }
        );

        csharpFile.WriteOutput(output);

        context.AddSource(
            appModel.EntryPointType.Name + ".FunctionHandlers.cs",
            GeneratedSource.Header(output.Output())
        );

        EmitEnumConverters(context, appModel, enums);

        // The test-time façades, in their own file. Separate because they are a different audience:
        // this one is the routing table, and that one is what a test types.
        var facades = TriggerFacadeGenerator.Generate(
            context,
            appModel,
            requestHandlers,
            context.CancellationToken
        );

        if (facades != null)
        {
            context.AddSource(
                appModel.EntryPointType.Name + ".Triggers.cs",
                GeneratedSource.Header(facades)
            );
        }
    }

    /// <summary>
    /// The enum converters, in a file of their own.
    /// </summary>
    /// <remarks>
    /// Written in the routing table's output mode rather than this generator's Global one. The
    /// emitter names an enum by its <c>global::</c>-qualified name, and Global mode qualifies that
    /// again, which does not compile.
    /// </remarks>
    private static void EmitEnumConverters(
        SourceProductionContext context,
        EntryPointSelector.Model appModel,
        IReadOnlyList<EnumVocabulary> enums
    )
    {
        if (enums.Count == 0)
        {
            return;
        }

        var csharpFile = new CSharpFileDefinition(appModel.EntryPointType.Namespace);
        var appClass = csharpFile.AddClass(appModel.EntryPointType.Name);

        appClass.Modifiers = ComponentModifier.Public | ComponentModifier.Partial;

        EnumWireConverterEmitter.Emit(
            appClass,
            enums,
            EnumWireConverterEmitter.FunctionContainerName
        );

        var output = new OutputContext();

        csharpFile.WriteOutput(output);

        context.AddSource(
            appModel.EntryPointType.Name
                + "."
                + EnumWireConverterEmitter.FunctionContainerName
                + ".cs",
            GeneratedSource.Header(output.Output())
        );
    }

    private static void CreateFunctionHandlerProviderClass(
        ImmutableArray<RequestHandlerModel> requestHandlers,
        ClassDefinition appClass,
        CancellationToken cancellationToken
    )
    {
        var providerClass = appClass.AddClass("FunctionHandlerProvider");
        providerClass.Modifiers = ComponentModifier.Private;
        providerClass.AddBaseType(KnownTypes.Requests.IFunctionHandlerProvider);

        // Constructor with IServiceProvider
        var field = providerClass.AddField(typeof(IServiceProvider), "_serviceProvider");

        var constructor = providerClass.AddConstructor();
        var spParam = constructor.AddParameter(typeof(IServiceProvider), "serviceProvider");
        constructor.Assign(spParam).To(field.Instance);

        // GetFunctionHandler method
        var method = providerClass.AddMethod("GetFunctionHandler");
        method.SetReturnType(KnownTypes.Requests.IExecutionRequestHandler.MakeNullable());
        var schemeParam = method.AddParameter(typeof(string), "scheme");
        var pathParam = method.AddParameter(typeof(string), "path");
        var serviceProviderParam = method.AddParameter(
            KnownTypes.DI.IServiceProvider,
            "serviceProvider"
        );

        if (requestHandlers.Length > 0)
        {
            // Handlers with explicit function names go in the switch.
            // Handlers without explicit names are catch-all: a Lambda hosting one operation never
            // sends a name worth matching. The route is rooted and the method name is not, so the
            // comparison trims - it used to compare two bare names, and prepending the root to
            // every route made every unnamed handler look named.
            bool Named(RequestHandlerModel handler) =>
                handler.Name.Path.Trim('/') != handler.HandlerMethod;

            var namedHandlers = requestHandlers.Where(Named).ToList();
            var defaultHandlers = requestHandlers.Where(handler => !Named(handler)).ToList();

            if (namedHandlers.Count > 0)
            {
                // One switch over the two joined, rather than a switch inside a switch. It costs a
                // concatenation per invocation and reads as the route it is - "QUEUE /orders" is
                // what a log line says and what the case label holds, so a missing route is found
                // by searching for the text in the error.
                var switchBlock = method.Switch(
                    new CodeOutputComponent("scheme + \" \" + path") { Indented = false }
                );

                foreach (var handler in namedHandlers)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var caseBlock = switchBlock.AddCase(
                        $"\"{handler.Name.Method} {handler.Name.Path}\""
                    );
                    caseBlock.Return(New(handler.InvokeHandlerType, serviceProviderParam));
                }
            }

            // Unnamed handlers match any function name (catch-all)
            if (defaultHandlers.Count > 0)
            {
                method.Return(New(defaultHandlers[0].InvokeHandlerType, serviceProviderParam));
                return;
            }
        }

        method.Return(new CodeOutputComponent("null"));
    }

    private static void SetupDiForFunctionHandlers(
        ImmutableArray<RequestHandlerModel> requestHandlers,
        ClassDefinition appClass,
        ITypeDefinition entryPointType,
        IReadOnlyList<EnumVocabulary> enums,
        CancellationToken cancellationToken
    )
    {
        var appNamespace = entryPointType.Namespace;
        var templateField = appClass.AddField(typeof(int), "_functionHandlersDi");

        templateField.Modifiers |= ComponentModifier.Static | ComponentModifier.Private;
        templateField.AddUsingNamespace(KnownTypes.Namespace.DependencyModules.Runtime.Helpers);
        templateField.InitializeValue = new CodeOutputComponent(
            $"DependencyRegistry<{appClass.Name}>.Add(FunctionHandlersDI)"
        );
        templateField.AddAttribute(
            TypeDefinition.Get("System.Diagnostics.CodeAnalysis", "DynamicDependency"),
            "nameof(FunctionHandlersDI)"
        );

        var diMethod = appClass.AddMethod("FunctionHandlersDI");
        diMethod.Modifiers |= ComponentModifier.Static | ComponentModifier.Private;

        var serviceCollection = diMethod.AddParameter(
            KnownTypes.DI.IServiceCollection,
            "serviceCollection"
        );

        // Dispatch beside the provider it dispatches through, so an application that compiled no
        // function handlers carries neither. This is what a host installs at the end of the
        // middleware chain, and it is how a host stays ignorant of which kind of handlers it serves.
        diMethod.AddIndentedStatement(
            serviceCollection.InvokeGeneric(
                "AddSingleton",
                new[]
                {
                    KnownTypes.Requests.IHandlerDispatch,
                    KnownTypes.Requests.FunctionDispatchFilter,
                }
            )
        );

        diMethod.AddIndentedStatement(
            serviceCollection.InvokeGeneric(
                "AddSingleton",
                new[]
                {
                    KnownTypes.Requests.IFunctionHandlerProvider,
                    // The nested provider by its full name: an empty-namespace TypeDefinition now
                    // means the global namespace, which Global mode qualifies - and
                    // global::FunctionHandlerProvider names nothing.
                    TypeDefinition.Get(appNamespace, appClass.Name + ".FunctionHandlerProvider"),
                }
            )
        );

        // Static handlers excluded on the terms RoutingTableGenerator gives: nothing resolves a
        // type whose handlers are all static, and a static class cannot be registered at all.
        var handlerTypes = requestHandlers
            .Where(m => !m.IsStatic)
            .Select(m => m.ControllerType)
            .Distinct();

        foreach (var handlerType in handlerTypes)
        {
            cancellationToken.ThrowIfCancellationRequested();

            diMethod.AddIndentedStatement(
                serviceCollection.InvokeGeneric("AddTransient", new[] { handlerType })
            );
        }

        EnumWireConverterEmitter.Register(
            diMethod,
            serviceCollection,
            entryPointType,
            enums,
            EnumWireConverterEmitter.FunctionContainerName
        );

        Validation.ParameterValidatorRegistration.Write(
            diMethod,
            serviceCollection,
            requestHandlers,
            cancellationToken
        );
    }

    public class CombinedComparer
        : IEqualityComparer<(
            EntryPointSelector.Model Left,
            ImmutableArray<RequestHandlerModel> Right
        )>
    {
        public bool Equals(
            (EntryPointSelector.Model Left, ImmutableArray<RequestHandlerModel> Right) x,
            (EntryPointSelector.Model Left, ImmutableArray<RequestHandlerModel> Right) y
        )
        {
            return x.Item1.Equals(y.Item1) && ((Object)x.Item2).Equals(y.Item2);
        }

        public int GetHashCode(
            (EntryPointSelector.Model Left, ImmutableArray<RequestHandlerModel> Right) obj
        )
        {
            unchecked
            {
                return (obj.Item1.GetHashCode() * 397) ^ obj.Item2.GetHashCodeAggregation();
            }
        }
    }
}
