using System.Globalization;
using CSharpAuthor;
using Hardened.Generation;
using Hardened.Generation.Models;
using Hardened.SourceGenerator.Models.Request;
using Hardened.SourceGenerator.Shared;

namespace Hardened.SourceGenerator.Requests;

/// <summary>
/// Turns an <see cref="OperationModel"/> into the <see cref="RequestHandlerModel"/> the emitters
/// consume.
/// </summary>
/// <remarks>
/// <para>
/// Lives in the spine both generator wrappers compile in, rather than beside the description
/// reader, because it is no longer only the described front-ends that need it: code-first is moving
/// onto the same model, and a bridge compiled into one generator is a bridge the other cannot cross.
/// </para>
/// <para>
/// Everything that reads a type from a string is here; everything that reads one from a compilation
/// hands it over through <see cref="OperationSymbols"/> and this prefers it. That is the whole of
/// what makes one model serve both.
/// </para>
/// </remarks>
internal static class SpecHandlerModelBuilder
{
    public static List<RequestHandlerModel> BuildModels(
        ServiceSpecModel spec,
        string modelsNamespace,
        string servicesNamespace,
        string generatedNamespace,
        string validationNamespace,
        IReadOnlyDictionary<string, OperationSymbols>? symbols = null
    )
    {
        var models = new List<RequestHandlerModel>();

        // Build lookup for x-filter-types by short name
        var filterTypeLookup = new Dictionary<string, FilterTypeModel>(
            StringComparer.OrdinalIgnoreCase
        );
        foreach (var ft in spec.FilterTypes)
        {
            filterTypeLookup[ft.Name] = ft;
        }

        foreach (var service in spec.Services)
        {
            var interfaceName = NamingHelper.ToInterfaceName(service.TypeBaseName);
            var serviceType = TypeDefinition.Get(servicesNamespace, interfaceName);
            var handlerClassPrefix = NamingHelper.ToControllerName(service.TypeBaseName);

            foreach (var operation in service.Operations)
            {
                var model = BuildHandlerModel(
                    operation,
                    serviceType,
                    handlerClassPrefix,
                    modelsNamespace,
                    generatedNamespace,
                    validationNamespace,
                    spec.ResponseModel,
                    spec.ValidatedOperations,
                    filterTypeLookup,
                    spec.Schemas,
                    service.DispatchHeader,
                    Symbols(symbols, operation),
                    service.TagDescription,
                    spec.BindCancellationToken,
                    spec.FileName
                );
                models.Add(model);
            }
        }

        return models;
    }

    /// <summary>
    /// Derives the controller name from an interface name.
    /// e.g. "IPetService" → strip "I" prefix and "Service" suffix → "Pet" → "PetController"
    /// </summary>
    internal static string DeriveControllerName(string interfaceName)
    {
        var name = interfaceName;

        // Strip leading "I" if followed by uppercase
        if (name.Length > 1 && name[0] == 'I' && char.IsUpper(name[1]))
        {
            name = name.Substring(1);
        }

        // Strip trailing "Service"
        if (name.EndsWith("Service"))
        {
            name = name.Substring(0, name.Length - "Service".Length);
        }

        return name + "Controller";
    }

    private static RequestHandlerModel BuildHandlerModel(
        OperationModel operation,
        ITypeDefinition serviceType,
        string handlerClassPrefix,
        string modelsNamespace,
        string generatedNamespace,
        string validationNamespace,
        SpecResponseModel responseModel,
        IReadOnlyList<ValidatedOperationModel> validatedOperations,
        Dictionary<string, FilterTypeModel> filterTypeLookup,
        IReadOnlyList<SchemaModel> schemas,
        string? dispatchHeader = null,
        OperationSymbols? symbols = null,
        string? tagDescription = null,
        bool bindCancellationToken = false,
        string specFileName = ""
    )
    {
        var methodName = operation.MethodName;

        // Derived by convention from the service's name for a described application, because a
        // description names no C# types. An application that declared its own says so through
        // OperationSymbols, and its names are not guessable from anything in the model - the
        // handler class is named for a controller nobody wrote down here.
        var invokeHandlerType =
            symbols?.InvokeHandlerType
            ?? TypeDefinition.Get(generatedNamespace, $"{handlerClassPrefix}_{methodName}");

        var declaringType = symbols?.ControllerType ?? serviceType;

        // The header comes from the service and the token from the operation, because that is where
        // each is declared - a protocol names the header once and every operation carries its own
        // target. Both null is ordinary path routing.
        var nameModel = new RequestHandlerNameModel(
            ConstrainedPath(operation),
            operation.HttpMethod,
            dispatchHeader,
            operation.DispatchKey
        );

        var parameters = BuildParameters(
            operation,
            modelsNamespace,
            schemas,
            symbols,
            bindCancellationToken
        );
        var responseInfo =
            symbols?.ResponseInformation
            ?? BuildResponseInfo(operation, schemas, modelsNamespace, responseModel, specFileName);

        var filters = new List<AttributeModel>();

        // The validation the build task emitted for this operation, if any. The names come from the
        // model rather than being derived here: the task named them, and deriving them a second time
        // is how the two drift.
        var validated = validatedOperations.FirstOrDefault(v =>
            v.OperationId == operation.OperationId
        );
        ITypeDefinition? parametersInterface = null;

        if (validated != null)
        {
            parametersInterface = TypeDefinition.Get(validationNamespace, validated.InterfaceName);

            // No validator argument: the attribute resolves every IValidatorFor<T> registered for
            // the interface, which is what lets a hand-written one run alongside the generated one.
            // Registration is emitted by ValidationModules.SourceGenerator into this application's
            // entry point, so nothing has to be wired by hand.
            filters.Add(
                new AttributeModel(
                    new GenericTypeDefinition(
                        TypeDefinitionEnum.ClassDefinition,
                        "Hardened.Requests.Runtime.Validation",
                        "ValidateAttribute",
                        new[] { parametersInterface }
                    ),
                    "",
                    ""
                )
            );
        }

        // What the description said this operation requires of its caller.
        //
        // Emitted as one more entry in the handler's metadata rather than handed to
        // ExecutionRequestHandlerInfo directly, because that reads
        // `requirement ?? RequirementFrom(Metadata)` - passing it there would silence an
        // [AuthorizeGrants] written on the implementation instead of composing with it.
        if (AuthorizationExpression(operation) is { } authorization)
        {
            filters.Add(
                new AttributeModel(
                    TypeDefinition.Get(
                        "Hardened.Requests.Runtime.Authorization",
                        "DescribedAuthorization"
                    ),
                    authorization,
                    ""
                )
            );
        }

        // The deadline the description declared, as the same attribute a code-first handler would
        // carry. Metadata rather than a constructor argument on ExecutionRequestHandlerInfo,
        // because that reads `timeout ?? TimeoutFrom(Metadata)` - so a budget in the model and a
        // [Timeout] on the implementation resolve against each other by the runtime's own
        // nearest-wins rule instead of the model silently winning.
        if (operation.Timeout is { } timeout)
        {
            var written = $"Milliseconds = {timeout.Milliseconds}";

            if (timeout.Status != 504)
            {
                written += $", Status = {timeout.Status}";
            }

            if (timeout.RetryAfterSeconds > 0)
            {
                written += $", RetryAfterSeconds = {timeout.RetryAfterSeconds}";
            }

            filters.Add(
                new AttributeModel(
                    TypeDefinition.Get("Hardened.Requests.Runtime.Filters", "TimeoutAttribute"),
                    "",
                    written
                )
            );
        }

        // The validation mode the description declared, as the same attribute a code-first handler
        // would carry, for the reason the deadline above is one: the runtime reads it from the
        // metadata, where an application-wide declaration on the module is merged beside it.
        if (operation.ValidationMode is { } validationMode)
        {
            filters.Add(
                new AttributeModel(
                    TypeDefinition.Get(
                        "Hardened.Requests.Runtime.Validation",
                        "ValidationModeAttribute"
                    ),
                    "global::ValidationModules.ValidationStopMode." + validationMode,
                    ""
                )
            );
        }

        // Wire in x-filters as typed attribute instances
        foreach (var filterInstance in operation.FilterInstances)
        {
            if (filterTypeLookup.TryGetValue(filterInstance.FilterTypeName, out var filterType))
            {
                var attrType = TypeDefinition.Get(filterType.Namespace, filterType.ClassName);

                // Build property assignment string: "MaxRequests = 100, WindowSeconds = 60"
                var propAssignment = string.Join(
                    ", ",
                    filterInstance.PropertyValues.Select(kvp =>
                        $"{kvp.Key} = {FormatPropertyValue(kvp.Key, kvp.Value, filterType)}"
                    )
                );

                filters.Add(new AttributeModel(attrType, "", propAssignment));
            }
        }

        return new RequestHandlerModel(
            nameModel,
            declaringType,
            methodName,
            invokeHandlerType,
            parameters,
            responseInfo,
            filters
        )
        {
            ParametersInterface = parametersInterface,
            RequestInterfaceNames = operation.RequestInterfaces,

            // Republished, so a description that declared a deadline still declares one after a
            // round trip through this generator. Without it a model's budget survived into the
            // running service and vanished from the document that service serves, which is the
            // half of the contract anyone else reads.
            DeclaredTimeout = operation.Timeout is { } declared
                ? (declared.Milliseconds, declared.Status, declared.RetryAfterSeconds)
                : null,

            // Republished for the same reason.
            DeclaredValidationMode = operation.ValidationMode,

            // The payload shapes, from the model. JsonSchemaWriter cannot produce these here - it
            // walks a type symbol, and these types are written by the build task rather than
            // declared in the consumer's source - so the published document carried paths and
            // operation ids and no schemas at all.
            // A named body is a reference; a scalar one the contract typed without naming has to
            // be written inline, the way a scalar response already is. Without the second arm a
            // blob payload published no requestBody at all, so a generated client sent a bodyless
            // request to an operation whose whole point is the body.
            RequestSchema =
                SpecSchemaWriter.ForRef(operation.RequestBodyRef, schemas)
                ?? SpecSchemaWriter.ForScalar(
                    operation.RequestBodyType,
                    operation.RequestBodyFormat
                ),

            // Only where the contract named something other than JSON, so the writer's default
            // stays the default rather than being restated on every operation.
            //
            // Falling back to the parameter, because a code-first handler has no contract to have
            // named one and the writer's default is the one media type a blob body cannot be. A
            // byte[] parameter published application/json and a schema of format binary, so a
            // generated client sent a multipart part labelled JSON to a route that reads bytes.
            RequestContentType =
                operation.RequestBodyContentType is { } contentType
                && contentType != "application/json"
                    ? contentType
                    : RawBodyContentType(parameters),
            ResponseSchemas = BuildResponseSchemas(
                operation,
                schemas,
                responseInfo.DeclaredErrorBodiesExpression,
                modelsNamespace,
                specFileName
            ),

            // One item of a streamed response, which the document writer publishes as itemSchema
            // and as the array of it under schema, beside the description and headers the
            // success declares in ResponseSchemas. Null for every operation that streams nothing.
            ResponseSchema = SpecSchemaWriter.ForRef(operation.ItemSchemaRef, schemas),

            // What the operation says about itself. Carried here rather than left to each caller,
            // because a handler model that has lost its summary cannot be told from one whose
            // operation never had a summary - and the document written from it is silently poorer.
            OperationId = operation.OperationId,
            Tag = operation.Tag,
            TagDescription = tagDescription,
            Summary = operation.Summary,
            Description = operation.Description,
            IsDeprecated = operation.IsDeprecated,
            SecurityRequirements = operation.SecurityRequirements,
            // Parameter interfaces and body constraints both end at the same generated 400. Only
            // for a described operation: everything a description constrains reaches a generated
            // validator, while a code-first operation's bridge model carries required-ness and no
            // body facts, so the same test would promise a 400 nothing generates. Symbols are how
            // code-first announces itself.
            HasGeneratedValidation =
                validated != null || (symbols == null && operation.HasValidationConstraints),
        };
    }

    /// <summary>
    /// Formats a property value as a C# literal based on the property's type
    /// from the filter type definition.
    /// </summary>
    private static string FormatPropertyValue(
        string propertyName,
        string value,
        FilterTypeModel filterType
    )
    {
        var prop = filterType.Properties.FirstOrDefault(p =>
            string.Equals(p.Name, propertyName, StringComparison.OrdinalIgnoreCase)
        );

        if (prop?.EnumType != null)
        {
            return $"{prop.EnumType}.{value}";
        }

        var csType = prop?.CSharpType ?? "string";

        return csType switch
        {
            "int" or "long" or "float" or "double" => value,
            "bool" => value.ToLowerInvariant(),
            _ => $"\"{value.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"",
        };
    }

    private static IReadOnlyList<RequestParameterInformation> BuildParameters(
        OperationModel operation,
        string modelsNamespace,
        IReadOnlyList<SchemaModel> schemas,
        OperationSymbols? symbols = null,
        bool bindCancellationToken = false
    )
    {
        var parameters = new List<RequestParameterInformation>();
        var index = 0;

        foreach (var param in operation.Parameters)
        {
            // A described enum can arrive as a bare reference: Smithy's Describe() returns the
            // shape's Ref and nothing else, so the document writer fell back to the C# type and
            // published {"type":"string"} with no vocabulary. Resolved against the schema list the
            // way response schemas already are, onto the parameter the writer reads. OpenAPI
            // parameters are unaffected, because that parser inlines enum values at parse time.
            if (param.Ref != null && param.EnumValues is not { Count: > 0 })
            {
                var referenced = NamingHelper.ToPascalCase(TypeMapper.GetRefName(param.Ref));

                foreach (var schema in schemas)
                {
                    if (
                        schema.Kind == SchemaKind.Enum
                        && NamingHelper.ToPascalCase(schema.Name) == referenced
                    )
                    {
                        param.EnumValues = new List<string>(schema.EnumValues);
                        param.Type ??= "string";

                        break;
                    }
                }
            }

            // Still needed either way: the default literal is formatted against the C# spelling.
            var csType = TypeMapper.MapParameterToCSharpType(param);

            // A model built from a compilation already holds the type; only a described one has to
            // spell it and map it back. See OperationSymbols.
            var typeDefinition =
                symbols?.Parameter(param.Name)
                ?? TypeMapper.GetTypeDefinition(modelsNamespace, csType, param.IsCSharpNullable);

            // Every location the specification allows is bound. The interface emitter and the
            // validation parameters interface take the same set - widen one without the others and
            // the generated Parameters class stops implementing its own interface.
            var bindType =
                symbols?.ParameterBindings != null
                && symbols.ParameterBindings.TryGetValue(param.Name, out var recorded)
                    ? recorded
                    : param.In switch
                    {
                        "path" => ParameterBindType.Path,
                        "query" => ParameterBindType.QueryString,
                        "header" => ParameterBindType.Header,
                        "cookie" => ParameterBindType.Cookie,
                        _ => ParameterBindType.QueryString,
                    };

            parameters.Add(
                new RequestParameterInformation(
                    typeDefinition,
                    param.MemberName,
                    param.IsRequired,
                    // Drives ParseWithDefault in the binder, so an absent value arrives as the
                    // specification's default rather than as null.
                    Default(symbols, param.Name) ?? DefaultLiteral.Format(param.Default, csType),
                    bindType,
                    param.Name,
                    index++,
                    Attribute(symbols, param.Name)
                )
                {
                    // The prose the contract gives this parameter, for the published document. The
                    // binder does not read it.
                    Description = param.Description,
                    // The declaration itself rides along for the same reader. The eight constructor
                    // arguments above are what routing and binding need; the wire type, the constraint
                    // bounds and the enum vocabulary are facts only the document wants, and carrying
                    // the model beats re-deriving them from the C# type, which can only guess.
                    SpecParameter = param,
                    // The component the declaration refers to, so the document publishes the
                    // reference rather than the inline copy above.
                    SpecSchema = SpecSchemaWriter.ForRef(
                        param.Ref ?? (param.IsArray ? param.ArrayItemsRef : null),
                        schemas
                    ),
                    // And what a hand-written handler's parameter constrains, which its description
                    // carried through here from the compilation because it has no typed slot on the
                    // way in: the writer splices it beside the schema it derives from the C# type.
                    SchemaFacets = param.SchemaFacets,
                    SchemaDefault = param.SchemaDefault,
                    RequiredByConstraint = param.RequiredByConstraint,
                    Model =
                        symbols?.ParameterModels != null
                        && symbols.ParameterModels.TryGetValue(param.Name, out var model)
                            ? model
                            : null,
                }
            );
        }

        if (symbols?.RequestBodyType is { } knownBodyType)
        {
            parameters.Add(
                new RequestParameterInformation(
                    knownBodyType,
                    symbols?.RequestBodyName ?? "body",
                    true,
                    null,
                    ParameterBindType.Body,
                    "",
                    index++,
                    constructorRequiresServices: symbols?.RequestBodyRequiresServices ?? false,
                    registeredAsService: symbols?.RequestBodyRegisteredAsService ?? false
                )
                {
                    IsRawBody = symbols?.RequestBodyIsRaw ?? IsRawBodyType(knownBodyType),
                }
            );
        }
        else if (operation.RequestBodyRef != null)
        {
            var bodyTypeName = NamingHelper.ToPascalCase(
                TypeMapper.GetRefName(operation.RequestBodyRef)
            );
            var bodyType = TypeDefinition.Get(modelsNamespace, bodyTypeName);

            parameters.Add(
                new RequestParameterInformation(
                    bodyType,
                    "body",
                    true,
                    null,
                    ParameterBindType.Body,
                    "",
                    index++
                )
            );
        }
        else if (operation.RequestBodyType != null)
        {
            // The format too, so the bound parameter is the type the generated interface declares.
            // ServiceInterfaceEmitter reads the same pair; the two disagreeing is a signature the
            // dispatch cannot call.
            var csType = TypeMapper.MapToCSharpType(
                operation.RequestBodyType,
                operation.RequestBodyFormat
            );

            var isRawBody = IsRawDescribedBody(operation, csType);

            // The array type itself for a raw body, because the binder reads the bytes where the
            // parameter type is an array and hands over the stream otherwise. TypeMapper spells
            // byte[] as a type named Byte[], which is not an array.
            var bodyType = isRawBody
                ? TypeDefinition.Get(typeof(byte[]))
                : TypeMapper.GetTypeDefinition(modelsNamespace, csType, false);

            parameters.Add(
                new RequestParameterInformation(
                    bodyType,
                    "body",
                    true,
                    null,
                    ParameterBindType.Body,
                    "",
                    index++
                )
                {
                    // A contract's blob payload reaches the same binder a code-first byte[] does,
                    // so both read the bytes rather than the JSON.
                    IsRawBody = isRawBody,
                }
            );
        }

        // Last, matching the parameter ServiceInterfaceEmitter puts at the end of the same
        // signature. Bound the way a code-first handler's own CancellationToken parameter is, so
        // the value read is whatever the context holds at FilterOrder.Serialization - which is
        // inside TimeoutFilter's span, and therefore the budget's token rather than the transport's.
        //
        // Only where the signature came from a description. A hand-written handler declares its own
        // parameters and the front end has already read them, so adding one here would be a second
        // token the method never asked for.
        if (bindCancellationToken && symbols == null)
        {
            parameters.Add(
                new RequestParameterInformation(
                    TypeDefinition.Get("System.Threading", "CancellationToken"),
                    "cancellationToken",
                    true,
                    null,
                    ParameterBindType.CancellationToken,
                    "",
                    index++
                )
            );
        }

        return Ordered(parameters, symbols);
    }

    /// <summary>
    /// <c>application/octet-stream</c> where the body is bytes, or null for every other operation.
    /// </summary>
    /// <remarks>
    /// Read off the bound parameter rather than asserted per front end, so a described blob payload
    /// and a hand-written <c>byte[]</c> publish the same <c>requestBody</c>. Null leaves the
    /// document writer's own default, which is JSON.
    /// </remarks>
    private static string? RawBodyContentType(IReadOnlyList<RequestParameterInformation> parameters)
    {
        foreach (var parameter in parameters)
        {
            if (parameter.BindingType == ParameterBindType.Body && parameter.IsRawBody)
            {
                return "application/octet-stream";
            }
        }

        return null;
    }

    /// <summary>
    /// Whether a described scalar body is the bytes themselves rather than a JSON document.
    /// </summary>
    /// <remarks>
    /// A <c>byte[]</c> body is raw where the description says <c>binary</c>, which is what a Smithy
    /// <c>@httpPayload</c> blob and an OpenAPI <c>format: binary</c> body are, or where its media
    /// type is not JSON. Under a JSON media type a <c>byte</c> body is a base64 string, and the JSON
    /// reader decodes it.
    /// </remarks>
    private static bool IsRawDescribedBody(OperationModel operation, string csType)
    {
        if (csType != "byte[]")
        {
            return false;
        }

        if (operation.RequestBodyFormat == "binary")
        {
            return true;
        }

        var mediaType = operation.RequestBodyContentType?.Split(';')[0].Trim() ?? "";

        return !(
            mediaType.Length == 0
            || mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase)
        );
    }

    /// <summary>
    /// Whether a bound body type is the payload rather than a shape to read out of one.
    /// </summary>
    /// <remarks>
    /// The type as it was bound, because a described operation has no symbol to ask. It names
    /// exactly <c>byte[]</c> and <c>System.IO.Stream</c>, which is what a contract's blob payload
    /// and a hand-written parameter both map to. A <c>Stream</c> subclass is the case this cannot
    /// see, and the front end that has a symbol answers that one before this is reached - see
    /// <c>OperationSymbols.RequestBodyIsRaw</c>.
    /// </remarks>
    private static bool IsRawBodyType(ITypeDefinition bodyType) =>
        bodyType.IsArray && bodyType.Name is "Byte" or "byte"
        || bodyType is { Namespace: "System.IO", Name: "Stream" };

    /// <summary>
    /// The media types the contract declares that the framework's own writers do not cover,
    /// comma-joined, or null.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The same question the attribute-routed transform asks of <c>[Produces]</c>, and a candidate
    /// here is settled the same way: <c>ContentTypeDiagnostics.Report</c> drops the ones a
    /// serializer in reach declares. <c>application/json</c> always has a writer.
    /// <c>application/problem+json</c> has one for a failure, and a contract declaring it for a
    /// success is refused at run time, so there it is a candidate like any other.
    /// </para>
    /// <para>
    /// A streamed operation is not asked: its media types are the framing's. Neither is a media
    /// type whose <c>itemSchema</c> generated no stream. The build task reported that one, with the
    /// reason nothing writes it.
    /// </para>
    /// </remarks>
    private static string? UnproducibleContentTypes(
        OperationModel operation,
        bool successIsWrittenByTheHandler
    )
    {
        // Nothing negotiated, so nothing refused: a dispatch protocol names one media type for the
        // document and every response is written by the default serializer.
        if (operation.ProducedContentTypes.Count == 0)
        {
            return null;
        }

        var candidates = new List<string>();

        if (!successIsWrittenByTheHandler)
        {
            foreach (var contentType in operation.SuccessContentTypes)
            {
                Consider(contentType, failure: false, candidates);
            }
        }

        foreach (var contentType in operation.ErrorContentTypes)
        {
            Consider(contentType, failure: true, candidates);
        }

        foreach (var item in operation.UnstreamedItems)
        {
            candidates.Remove(item.ContentType.Trim());
        }

        return candidates.Count == 0 ? null : string.Join(",", candidates);
    }

    /// <summary>
    /// Whether the primary success is a string, which the handler writes as text itself.
    /// </summary>
    /// <remarks>
    /// The reading <see cref="BuildResponseInfo"/> makes of the same fields, for the path that
    /// builds a response set rather than a single return type.
    /// </remarks>
    private static bool PrimarySuccessIsText(OperationModel operation) =>
        operation.ResponseRef == null
        && !operation.ResponseIsArray
        && operation.ResponseType != null
        && TypeMapper.MapToCSharpType(operation.ResponseType, operation.ResponseFormat) == "string";

    /// <remarks>
    /// <c>text/html</c> on a success is left to the view check: a view writes it, and a contract
    /// declaring it for a model is held to having one where the implementation is read.
    /// </remarks>
    private static void Consider(string contentType, bool failure, List<string> candidates)
    {
        var trimmed = contentType.Trim();

        if (
            trimmed.Length == 0
            || trimmed.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || (
                failure
                && trimmed.Equals("application/problem+json", StringComparison.OrdinalIgnoreCase)
            )
            || (!failure && trimmed.Equals("text/html", StringComparison.OrdinalIgnoreCase))
            || candidates.Contains(trimmed)
        )
        {
            return;
        }

        candidates.Add(trimmed);
    }

    /// <summary>The list as the model carries it, or null where the contract said nothing.</summary>
    private static string? Joined(List<string> contentTypes) =>
        contentTypes.Count > 0 ? string.Join(",", contentTypes) : null;

    private static ResponseInformationModel BuildResponseInfo(
        OperationModel operation,
        IReadOnlyList<SchemaModel> schemas,
        string modelsNamespace,
        SpecResponseModel responseModel,
        string specFileName
    )
    {
        ITypeDefinition? returnType = null;
        var returnsText = false;

        // A stream, ahead of everything else, exactly as ServiceInterfaceEmitter.GetReturnType
        // decides it: itemSchema means the body is many of the item one after another, so the
        // interface says IAsyncEnumerable<T> and this has to describe the handler that fills it the
        // way a code-first IAsyncEnumerable<T> handler is described. IsAsync stays false because
        // the enumerable is handed to the pipeline rather than awaited - the invoke method awaited
        // it before, which is CS9353 in generated code - and there is no response set, because a
        // stream's refusals are thrown before the first item, as they are code-first.
        if (operation.ItemSchemaRef != null)
        {
            var itemType = TypeDefinition.Get(
                modelsNamespace,
                NamingHelper.ToPascalCase(TypeMapper.GetRefName(operation.ItemSchemaRef))
            );

            return new ResponseInformationModel
            {
                IsAsync = false,
                IsAsyncEnumerable = true,
                AsyncEnumerableItemType = itemType,
                ReturnType = new GenericTypeDefinition(
                    TypeDefinitionEnum.InterfaceDefinition,
                    "System.Collections.Generic",
                    "IAsyncEnumerable",
                    new[] { itemType }
                ),
                StreamFraming = StreamFramingFor(operation.ResponseContentType),
                DeclaredContentType = operation.ResponseContentType,
                RendersAModel = true,
                ProducedContentTypes =
                    operation.ProducedContentTypes.Count > 0
                        ? string.Join(",", operation.ProducedContentTypes)
                        : null,
                SuccessContentTypes = Joined(operation.SuccessContentTypes),
                ErrorContentTypes = Joined(operation.ErrorContentTypes),
                ValidationErrorStatus = DeclaredValidationStatus(operation),
                DeclaredErrorBodiesExpression = DeclaredErrorBodies(
                    operation,
                    schemas,
                    modelsNamespace,
                    specFileName
                ),
                DeclaredErrorConversionsExpression = DeclaredErrorConversions(
                    operation,
                    schemas,
                    modelsNamespace
                ),
            };
        }

        // The declared set, ahead of everything below, exactly as ServiceInterfaceEmitter.GetReturnType
        // decides it - because that emitter writes the signature this dispatch has to fill.
        var unionCases = BuildUnionCases(operation, responseModel, modelsNamespace);

        if (unionCases != null)
        {
            return new ResponseInformationModel
            {
                IsAsync = true,
                ReturnType = new GenericTypeDefinition(
                    typeof(Task<>),
                    new[]
                    {
                        TypeDefinition.Get(
                            modelsNamespace,
                            ResponseSetPlan.ContainerName(operation)
                        ),
                    }
                ),
                DeclaredContentType = operation.ResponseContentType,
                RendersAModel = true,
                ProducedContentTypes =
                    operation.ProducedContentTypes.Count > 0
                        ? string.Join(",", operation.ProducedContentTypes)
                        : null,
                SuccessContentTypes = Joined(operation.SuccessContentTypes),
                ErrorContentTypes = Joined(operation.ErrorContentTypes),
                ValidationErrorStatus = DeclaredValidationStatus(operation),
                UnionCases = unionCases,
                UnproducibleContentTypeDiagnostic = UnproducibleContentTypes(
                    operation,
                    successIsWrittenByTheHandler: operation.RawBytesResponse
                        || PrimarySuccessIsText(operation)
                ),

                // On this path too, and on the stream above. A declared error is a returned case
                // here rather than a throw, but the refusals the pipeline raises are neither - an
                // unauthenticated caller is refused before the handler runs whatever shape its
                // success takes, so what that refusal writes cannot depend on the response model.
                DeclaredErrorBodiesExpression = DeclaredErrorBodies(
                    operation,
                    schemas,
                    modelsNamespace,
                    specFileName
                ),
                DeclaredErrorConversionsExpression = DeclaredErrorConversions(
                    operation,
                    schemas,
                    modelsNamespace
                ),
            };
        }

        if (operation.ResponseRef != null)
        {
            var typeName = NamingHelper.ToPascalCase(TypeMapper.GetRefName(operation.ResponseRef));
            returnType = TypeDefinition.Get(modelsNamespace, typeName);
        }
        else if (operation.ResponseIsArray && operation.ResponseArrayItemsRef != null)
        {
            var itemTypeName = NamingHelper.ToPascalCase(
                TypeMapper.GetRefName(operation.ResponseArrayItemsRef)
            );
            var itemType = TypeDefinition.Get(modelsNamespace, itemTypeName);
            returnType = new GenericTypeDefinition(typeof(List<>), new[] { itemType });
        }
        else if (
            operation.ResponseIsArray
            && operation.ResponseArrayItemsType != null
            && TypeMapper.MapToCSharpType(
                operation.ResponseArrayItemsType,
                operation.ResponseArrayItemsFormat
            )
                is var primitive
            && primitive != "object"
        )
        {
            // Kept in step with ServiceInterfaceEmitter.GetReturnType: the interface declares the
            // signature and this types the handler that implements it, so a divergence here is a
            // generated class that does not implement its own interface.
            returnType = new GenericTypeDefinition(
                typeof(List<>),
                new[] { TypeMapper.GetTypeDefinition(modelsNamespace, primitive, false) }
            );
        }
        else if (operation.ResponseType != null)
        {
            var csType = TypeMapper.MapToCSharpType(
                operation.ResponseType,
                operation.ResponseFormat
            );
            if (csType != "object")
            {
                returnType = TypeMapper.GetTypeDefinition(modelsNamespace, csType, false);
                returnsText = csType == "string";
            }
        }

        // byte[] in place of the string the schema asked for, when the operation opted in. Written
        // before the Task<> wrap so the signature comes out Task<byte[]>.
        if (operation.RawBytesResponse)
        {
            returnType = TypeDefinition.Get(typeof(byte[]));
        }

        if (returnType != null)
        {
            returnType = new GenericTypeDefinition(typeof(Task<>), new[] { returnType });
        }

        return new ResponseInformationModel
        {
            IsAsync = true,
            ReturnType = returnType,
            DeclaredContentType = operation.ResponseContentType,

            // The same statement the code-first side reads off a byte[] return type, made here
            // because this is where that return type is chosen. Nothing serializes this response.
            WritesRawBytes = operation.RawBytesResponse,

            // Wider by exactly string, and read for a different question: whether an error model
            // can go out under the media type this operation declared. A contract answering
            // text/plain returns a string the handler writes itself, so it cannot.
            ReturnsBytesOrText = operation.RawBytesResponse || returnsText,

            // What the contract declares that nothing here may write, for HRDR012. The handler
            // writes a text or byte success itself, so only its failures can be unwritable.
            UnproducibleContentTypeDiagnostic = UnproducibleContentTypes(
                operation,
                successIsWrittenByTheHandler: operation.RawBytesResponse || returnsText
            ),

            // The payload carries its own headers where the contract binds them to its members,
            // which is Smithy's @httpHeader on an output. There is no response set on this path, so
            // the dispatch has to apply them beside the assignment or they never reach the wire.
            ReturnTypeProvidesHeaders = ResponseSetPlan.PrimarySuccessCarriesHeaders(operation),

            // Carried so the implementation can be checked against the contract: a document
            // promising rendered HTML for a model needs a view, and there is nothing to serialize
            // an object as text/html without one.
            RendersAModel = operation.ResponseRef != null || operation.ResponseIsArray,

            // The status the description declared for the success response.
            //
            // 200 is not carried, because it is what the response already answers - a handler info
            // field naming it would be noise on every operation to say nothing. Anything else is
            // the document making a promise the service has to keep.
            DefaultStatusCode =
                operation.SuccessStatusCode == 200 ? null : operation.SuccessStatusCode,

            NullResponseBodyExpression = NullResponseBody(
                operation,
                schemas,
                modelsNamespace,
                specFileName
            ),

            DeclaredErrorBodiesExpression = DeclaredErrorBodies(
                operation,
                schemas,
                modelsNamespace,
                specFileName
            ),

            // And how a framework record the handler throws becomes that body.
            DeclaredErrorConversionsExpression = DeclaredErrorConversions(
                operation,
                schemas,
                modelsNamespace
            ),

            // The set the response is negotiated against. Empty means the description said nothing,
            // which leaves negotiation exactly as it was rather than declaring an empty set.
            ProducedContentTypes =
                operation.ProducedContentTypes.Count > 0
                    ? string.Join(",", operation.ProducedContentTypes)
                    : null,
            SuccessContentTypes = Joined(operation.SuccessContentTypes),
            ErrorContentTypes = Joined(operation.ErrorContentTypes),

            ValidationErrorStatus = DeclaredValidationStatus(operation),
        };
    }

    /// <summary>
    /// The status the contract declares validation failures answer with: a declared 422, the one
    /// status that names validation refusal. Arm C declared exactly this, the build published it,
    /// and the service answered the stock 400 - the declared status was wired to nothing.
    /// </summary>
    private static int? DeclaredValidationStatus(OperationModel operation) =>
        ValidationErrorBody.Status(operation) == 422 ? 422 : null;

    /// <summary>
    /// The generated instance a null return writes, named, or null where there is none.
    /// </summary>
    /// <remarks>
    /// Both the condition and the field name come from <c>DefaultErrorBody</c> rather than being
    /// restated here. The build task that writes the field runs in a different process and this
    /// never sees its output, so naming a field it declined to emit would produce code that does not
    /// compile - the shared decision is what stops the two drifting.
    /// </remarks>
    private static string? NullResponseBody(
        OperationModel operation,
        IReadOnlyList<SchemaModel> schemas,
        string modelsNamespace,
        string specFileName
    )
    {
        var schemaName = DefaultErrorBody.SchemaFor(operation);

        if (schemaName == null)
        {
            return null;
        }

        // Emitted only when every required member can be filled without inventing a value.
        if (
            DefaultErrorBody.Arguments(schemas, schemaName, DefaultErrorBody.NullResponseStatus)
            == null
        )
        {
            return null;
        }

        return Field(
            modelsNamespace,
            specFileName,
            schemaName,
            DefaultErrorBody.NullResponseStatus
        );
    }

    /// <summary>
    /// The bodies this operation's declared statuses answer with, as the dictionary literal the
    /// handler info takes - or null where the description declares none that can be filled.
    /// </summary>
    /// <remarks>
    /// The same generated fields <see cref="NullResponseBody"/> names, and the same shared decision
    /// behind them: a status whose schema has a required member nothing can fill gets no instance,
    /// so it is left out here and the refusal answers the generic model exactly as it did.
    /// </remarks>
    private static string? DeclaredErrorBodies(
        OperationModel operation,
        IReadOnlyList<SchemaModel> schemas,
        string modelsNamespace,
        string specFileName
    )
    {
        var entries = new List<string>();

        foreach (var declared in DefaultErrorBody.DeclaredBodies(operation))
        {
            if (
                DefaultErrorBody.Arguments(schemas, declared.SchemaName, declared.StatusCode)
                == null
            )
            {
                continue;
            }

            entries.Add(
                "{ "
                    + declared.StatusCode.ToString(CultureInfo.InvariantCulture)
                    + ", "
                    + Field(modelsNamespace, specFileName, declared.SchemaName, declared.StatusCode)
                    + " }"
            );
        }

        if (entries.Count == 0)
        {
            return null;
        }

        entries.Sort(System.StringComparer.Ordinal);

        return "new global::System.Collections.Generic.Dictionary<int, object> { "
            + string.Join(", ", entries)
            + " }";
    }

    /// <summary>
    /// How the framework's record for each declared status, thrown, becomes the body declared
    /// there, as the dictionary literal the handler info takes - or null where no declared body can
    /// be built from a record.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="ProblemConversion"/> decides which statuses convert and supplies the body's
    /// arguments, as it does for the operator a response set carries, so a thrown
    /// <c>NotFound</c> and a returned one send the same body. Only the body is built: the
    /// exception that carries a thrown record applies the record's headers itself.
    /// </para>
    /// <para>
    /// A status that declares more than one error converts nothing, because there is no saying
    /// which of the two bodies a thrown record meant.
    /// </para>
    /// <para>
    /// The validation status also converts a <c>RequestValidationError</c>, where
    /// <see cref="ValidationErrorBody"/> finds a member of the declared body to carry its field
    /// errors. That is the body the converter sends for a validation failure, with the fields to
    /// fix in it rather than only the status.
    /// </para>
    /// </remarks>
    private static string? DeclaredErrorConversions(
        OperationModel operation,
        IReadOnlyList<SchemaModel> schemas,
        string modelsNamespace
    )
    {
        var arms = new SortedDictionary<int, List<string>>();

        foreach (var error in operation.ErrorResponses)
        {
            if (
                operation.ErrorResponses.Count(other => other.StatusCode == error.StatusCode) > 1
                || ProblemConversion.For(error, schemas) is not { } plan
            )
            {
                continue;
            }

            var record = "global::" + ShippedResponses.Namespace + "." + plan.BareRecord;
            var arguments = string.Join(", ", ProblemConversion.Arguments(plan, schemas, "record"));

            Arm(arms, plan.StatusCode)
                .Add(
                    "value is "
                        + record
                        + " record ? new "
                        + Body(modelsNamespace, plan.SchemaName)
                        + "("
                        + arguments
                        + ")"
                );
        }

        var validationStatus = ValidationErrorBody.Status(operation);

        if (
            ValidationErrorBody.SchemaFor(operation, schemas) is { } validationSchema
            && ValidationErrorBody.Arguments(
                schemas,
                validationSchema,
                validationStatus,
                modelsNamespace
            )
                is { } validationArguments
        )
        {
            Arm(arms, validationStatus)
                .Add(
                    "value is "
                        + ValidationErrorBody.ErrorType
                        + " "
                        + ValidationErrorBody.Error
                        + " ? new "
                        + Body(modelsNamespace, validationSchema)
                        + "("
                        + string.Join(", ", validationArguments)
                        + ")"
                );
        }

        if (arms.Count == 0)
        {
            return null;
        }

        return "new global::System.Collections.Generic.Dictionary<int, global::System.Func<object, object?>> { "
            + string.Join(
                ", ",
                arms.Select(entry =>
                    "{ "
                    + entry.Key.ToString(CultureInfo.InvariantCulture)
                    + ", value => "
                    + string.Join(" : ", entry.Value)
                    + " : null }"
                )
            )
            + " }";

        static List<string> Arm(SortedDictionary<int, List<string>> arms, int status)
        {
            if (!arms.TryGetValue(status, out var list))
            {
                list = new List<string>();
                arms[status] = list;
            }

            return list;
        }

        static string Body(string modelsNamespace, string schemaName) =>
            "global::" + modelsNamespace + "." + NamingHelper.ToPascalCase(schemaName);
    }

    /// <summary>
    /// The filled body the handler info carries for this error, or null where it carries none.
    /// </summary>
    private static string? DeclaredInstance(
        ErrorResponseModel error,
        string? declaredErrorBodies,
        string modelsNamespace,
        string specFileName
    )
    {
        if (declaredErrorBodies == null || error.Ref == null)
        {
            return null;
        }

        var field = Field(
            modelsNamespace,
            specFileName,
            TypeMapper.GetRefName(error.Ref),
            error.StatusCode
        );

        return declaredErrorBodies.Contains(field) ? field : null;
    }

    /// <summary>The generated field holding one (schema, status) body, qualified.</summary>
    private static string Field(
        string modelsNamespace,
        string specFileName,
        string schemaName,
        int statusCode
    ) =>
        $"global::{modelsNamespace}.{DefaultErrorBody.HolderTypeName(specFileName)}."
        + DefaultErrorBody.FieldName(schemaName, statusCode);

    /// <summary>
    /// The described authorization as a <c>Requirement</c> expression, or null where the description
    /// declared none.
    /// </summary>
    /// <remarks>
    /// An OR of ANDs, which is the shape both sides already have: <c>security</c> is an array of
    /// alternatives whose entries are conjoined, and <c>Requirement</c> is a boolean algebra over
    /// grants. Written out rather than reduced - a single branch with a single grant emits
    /// <c>Grant("x")</c> and not <c>AnyOf(AllOf(Grant("x")))</c> - because this lands in a generated
    /// file somebody will read.
    /// </remarks>
    private static string? AuthorizationExpression(OperationModel operation)
    {
        if (operation.AuthorizationBranches.Count == 0)
        {
            return null;
        }

        var branches = new List<string>();

        foreach (var branch in operation.AuthorizationBranches)
        {
            var terms = new List<string>();

            foreach (var grant in branch.Grants)
            {
                terms.Add(
                    RequirementType
                        + ".Grant(\""
                        + grant.Replace("\\", "\\\\").Replace("\"", "\\\"")
                        + "\")"
                );
            }

            if (branch.RequiresAuthentication)
            {
                terms.Add(RequirementType + ".Authenticated()");
            }

            if (terms.Count == 0)
            {
                continue;
            }

            branches.Add(
                terms.Count == 1
                    ? terms[0]
                    : RequirementType + ".AllOf(" + string.Join(", ", terms) + ")"
            );
        }

        if (branches.Count == 0)
        {
            return null;
        }

        return branches.Count == 1
            ? branches[0]
            : RequirementType + ".AnyOf(" + string.Join(", ", branches) + ")";
    }

    private const string RequirementType =
        "global::Hardened.Requests.Abstract.Authorization.Requirement";

    /// <summary>
    /// The operation's declared response set, encoded for the shared dispatch emitter, or null
    /// where it answers with one type and throws.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This was missing, and its absence is the whole of why a specification-first response set did
    /// not work. InvokeMethodCodeGenerator emits a per-case switch when UnionCases is set and a
    /// plain assignment when it is not, and both directions share it - so the code-first path, which
    /// fills this from the return type's symbols, dispatched correctly while this one assigned the
    /// container itself. The wrapper went on the wire nested under its own Value member, at whatever
    /// status the operation would have answered anyway, and every declared error came back as a
    /// success carrying a Body property.
    /// </para>
    /// <para>
    /// Built from the contract rather than from symbols, because there are none here: this runs in a
    /// generator that is handed a parsed model and four namespaces, and reaching for a Compilation to
    /// resolve the generated container would defeat incrementality in the way EnabledFeatureSelector
    /// warns about. The contract already knows every case and its status.
    /// </para>
    /// <para>
    /// The branch order matches EmitContainer's, and every name comes from ResponseSetPlan, so the
    /// type the build task emits and the case this switches on cannot be spelled differently.
    /// </para>
    /// </remarks>
    private static string? BuildUnionCases(
        OperationModel operation,
        SpecResponseModel responseModel,
        string modelsNamespace
    )
    {
        if (!ResponseSetPlan.RequiresResponseSet(operation, responseModel))
        {
            return null;
        }

        var cases = new List<UnionCaseModel>();

        // The payload type itself, and only while it stays bare. A primary success whose headers
        // are declared beside the body rather than on it is emitted as a wrapper instead, and the
        // loop below picks it up - adding it here as well would put two branches in the union for
        // one status.
        if (ResponseSetPlan.PrimarySuccessIsBarePayload(operation))
        {
            cases.Add(
                new UnionCaseModel(
                    Qualified(modelsNamespace, PrimarySuccessTypeName(operation, modelsNamespace)),
                    operation.SuccessStatusCode,
                    // A bare payload applies headers when the headers are its own members, which is what
                    // Smithy's @httpHeader on an output produces.
                    appliesHeaders: ResponseSetPlan.PrimarySuccessCarriesHeaders(operation),
                    hasBody: true
                )
            );
        }

        foreach (var success in operation.SuccessResponses)
        {
            if (!ResponseSetPlan.NeedsSuccessCaseType(operation, success))
            {
                continue;
            }

            // A bodyless success is a case that serializes nothing - the 204 the union had no way to
            // express before. hasBody false is what makes the emitted switch set ShouldSerialize.
            //
            // Decided by the same three questions UnionResponseEmitter.PayloadType asks of the case
            // record it emits: a named schema, a list, or the scalar the contract typed without
            // naming. Keyed on Ref alone, a text/plain success - type: string, no $ref - built the
            // bodyless case a 204 gets, and the switch suppressed the one body the operation
            // existed to answer with.
            var bodyTypeName = SuccessBodyTypeName(success, modelsNamespace);
            var hasBody = bodyTypeName != null;

            cases.Add(
                new UnionCaseModel(
                    Qualified(
                        modelsNamespace,
                        ResponseSetPlan.CaseName(operation, success.StatusCode)
                    ),
                    success.StatusCode,
                    appliesHeaders: success.Headers.Count > 0,
                    hasBody: hasBody,
                    carriesBody: hasBody,
                    bodyTypeName: bodyTypeName
                )
            );
        }

        foreach (var error in operation.ErrorResponses)
        {
            cases.Add(ErrorCase(error, modelsNamespace));
        }

        return UnionResponseSelector.Encode(cases);
    }

    /// <summary>
    /// One declared error as a case of the switch: the type it resolves to, and what it answers
    /// with.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>ShippedResponses.For</c> decides, exactly as it does in <c>UnionResponseEmitter</c>. Most
    /// declared errors bind to a record the framework ships - <c>NotFound&lt;Problem&gt;</c> - and
    /// the switch arm names that rather than a type generated per operation; the rest name what the
    /// build task wrote, under the name <c>NameAllocator</c> put on the model.
    /// </para>
    /// <para>
    /// The three flags come from the bound record rather than being assumed. A generated error case
    /// always carried a body and never applied headers, so both were literals here; a shipped one
    /// may do neither - <c>NotAcceptable</c> serializes nothing - or both, since
    /// <c>RateLimited&lt;T&gt;</c> writes its own <c>Retry-After</c>.
    /// </para>
    /// </remarks>
    private static UnionCaseModel ErrorCase(ErrorResponseModel error, string modelsNamespace)
    {
        var payload =
            error.Ref == null
                ? null
                : Qualified(
                    modelsNamespace,
                    NamingHelper.ToPascalCase(TypeMapper.GetRefName(error.Ref))
                );

        var binding = ShippedResponses.For(error);

        if (binding == null)
        {
            // carriesBody, because a generated error case is a wrapper whose Body is the payload the
            // document declared. Sending the wrapper ships that payload nested under a Body member.
            return new UnionCaseModel(
                Qualified(modelsNamespace, error.TypeName!),
                error.StatusCode,
                appliesHeaders: error.Headers.Count > 0,
                hasBody: true,
                carriesBody: true,
                bodyTypeName: payload
            );
        }

        var shipped = binding.Value;
        var carriesBody = shipped.TakesBody && payload != null;

        return new UnionCaseModel(
            ShippedTypeName(shipped, payload),
            error.StatusCode,
            appliesHeaders: shipped.AppliesHeaders,
            hasBody: shipped.HasBody,
            carriesBody: carriesBody,
            bodyTypeName: carriesBody ? payload : null
        );
    }

    /// <summary>A bound shipped response as the fully qualified name the switch arm names it by.</summary>
    private static string ShippedTypeName(ShippedResponses.Binding shipped, string? payload)
    {
        var type = "global::" + ShippedResponses.Namespace + "." + shipped.TypeName;

        if (shipped.Marker == null)
        {
            return shipped.TakesBody && payload != null ? type + "<" + payload + ">" : type;
        }

        // Status<Http.Locked, Problem> - the escape hatch, for a registered status the framework
        // ships no record for.
        var marker =
            "global::"
            + ShippedResponses.Namespace
            + "."
            + ShippedResponses.MarkerHolderName
            + "."
            + shipped.Marker;

        return shipped.TakesBody && payload != null
            ? type + "<" + marker + ", " + payload + ">"
            : type + "<" + marker + ">";
    }

    /// <summary>
    /// The type a wrapped success's Body member carries, or null for a bodyless case.
    /// </summary>
    /// <remarks>
    /// Must answer as <c>UnionResponseEmitter.PayloadType</c> does, because that emitter writes the
    /// record whose Body the emitted switch reads - the two halves run in different processes and
    /// meet only in the generated code. A shape neither can type is a bodyless case in both, which
    /// is at least visible at the handler.
    /// </remarks>
    private static string? SuccessBodyTypeName(SuccessResponseModel success, string modelsNamespace)
    {
        if (success.Ref != null)
        {
            return Qualified(
                modelsNamespace,
                NamingHelper.ToPascalCase(TypeMapper.GetRefName(success.Ref))
            );
        }

        if (success.IsArray)
        {
            var item =
                success.ArrayItemsRef != null
                    ? Qualified(
                        modelsNamespace,
                        NamingHelper.ToPascalCase(TypeMapper.GetRefName(success.ArrayItemsRef))
                    )
                    : ScalarBodyTypeName(success.ArrayItemsType, null);

            return item == null ? null : "global::System.Collections.Generic.List<" + item + ">";
        }

        return ScalarBodyTypeName(success.Type, success.Format);
    }

    private static string? ScalarBodyTypeName(string? type, string? format)
    {
        if (string.IsNullOrEmpty(type) || type == "object")
        {
            return null;
        }

        return TypeMapper.MapToCSharpType(type!, format);
    }

    /// <summary>The primary success's own type name, which the union names directly.</summary>
    /// <remarks>
    /// The list's item is qualified here, because <see cref="Qualified"/> sees the System. prefix
    /// and stops at the outer type - which emitted <c>case List&lt;Pet&gt;</c> with a bare
    /// <c>Pet</c> into a file with no using for it, CS0246 in generated code.
    /// </remarks>
    private static string PrimarySuccessTypeName(
        OperationModel operation,
        string modelsNamespace
    ) =>
        operation.ResponseRef != null
            ? NamingHelper.ToPascalCase(TypeMapper.GetRefName(operation.ResponseRef))
            : "System.Collections.Generic.List<global::"
                + modelsNamespace
                + "."
                + NamingHelper.ToPascalCase(TypeMapper.GetRefName(operation.ResponseArrayItemsRef!))
                + ">";

    /// <summary>
    /// global:: qualified, which is the form UnionCaseModel.TypeName is emitted as.
    /// </summary>
    /// <remarks>
    /// The code-first side gets this from SymbolDisplayFormat.FullyQualifiedFormat. There is no
    /// symbol here, so it is spelled - and it has to agree, because the emitted switch writes the
    /// string straight into a case label.
    /// </remarks>
    private static string Qualified(string modelsNamespace, string typeName) =>
        typeName.StartsWith("System.", System.StringComparison.Ordinal)
            ? "global::" + typeName
            : "global::" + modelsNamespace + "." + typeName;

    /// <summary>
    /// The operation's path with each constrained path parameter carrying its route constraint.
    /// </summary>
    /// <remarks>
    /// The description says <c>/vans/{vin}</c> and declares the pattern separately; a route
    /// template says <c>/vans/{vin:spec_p_9cdd0a7f}</c>. The build task sets a route constraint
    /// only where two operations share a route's shape and the pattern is what tells them apart,
    /// so most described paths come through unchanged and the validator checks their patterns.
    /// </remarks>
    private static string ConstrainedPath(OperationModel operation)
    {
        var path = operation.Path;

        foreach (var parameter in operation.Parameters)
        {
            if (parameter.RouteConstraint == null)
            {
                continue;
            }

            path = path.Replace(
                "{" + parameter.Name + "}",
                "{" + parameter.Name + ":" + parameter.RouteConstraint + "}"
            );
        }

        return path;
    }

    /// <summary>The symbols recorded for one operation, if any.</summary>
    private static OperationSymbols? Symbols(
        IReadOnlyDictionary<string, OperationSymbols>? symbols,
        OperationModel operation
    ) =>
        symbols != null && symbols.TryGetValue(operation.OperationId, out var found) ? found : null;

    private static string? Default(OperationSymbols? symbols, string name) =>
        symbols?.ParameterDefaults != null
        && symbols.ParameterDefaults.TryGetValue(name, out var value)
            ? value
            : null;

    private static AttributeModel? Attribute(OperationSymbols? symbols, string name) =>
        symbols?.ParameterAttributes != null
        && symbols.ParameterAttributes.TryGetValue(name, out var attribute)
            ? attribute
            : null;

    /// <summary>
    /// Declaration order, when the builder recorded it.
    /// </summary>
    /// <remarks>
    /// A description lists its parameters and names its body separately, so recombining them can
    /// only ever put the body first or last. A method signature interleaves them, and the generated
    /// binder reads positionally.
    /// </remarks>
    private static IReadOnlyList<RequestParameterInformation> Ordered(
        List<RequestParameterInformation> parameters,
        OperationSymbols? symbols
    )
    {
        if (symbols?.ParameterOrder == null)
        {
            return parameters;
        }

        var order = symbols.ParameterOrder;

        return parameters
            .OrderBy(parameter =>
            {
                var at = order.IndexOf(parameter.BindingName);

                return at < 0 ? order.IndexOf(parameter.Name) : at;
            })
            .Select((parameter, index) => parameter.WithIndex(index))
            .ToList();
    }

    /// <summary>
    /// The framing a described stream is sent with, from the media type the contract declares.
    /// </summary>
    /// <remarks>
    /// The runtime frames a stream two ways, and a code-first handler names one with
    /// <c>[ServerSentEvents]</c> or takes newline-delimited JSON by naming nothing. A contract names
    /// the media type instead, so this is the same choice read from the other end:
    /// <c>text/event-stream</c> is the event framing, and anything else is one JSON document per
    /// line, which is what the document then declares.
    /// </remarks>
    private static string? StreamFramingFor(string? contentType) =>
        string.Equals(contentType, "text/event-stream", StringComparison.OrdinalIgnoreCase)
            ? StreamFramingNames.ServerSentEvents
            : null;

    /// <summary>
    /// Every status the operation declares, with the payload declared for it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Successes and errors both, because a document that describes only the happy path leaves a
    /// generated client with no branch for the 404 the contract promised. The response's own
    /// description wins over the status's standard wording.
    /// </para>
    /// <para>
    /// A failure whose body the handler info carries as a filled instance says so, because that is
    /// the body the framework writes when it refuses at that status itself. Read from the same
    /// expression the handler info is emitted from, so the document and the runtime cannot
    /// disagree about which statuses have one.
    /// </para>
    /// </remarks>
    private static IReadOnlyList<ResponseSchemaModel> BuildResponseSchemas(
        OperationModel operation,
        IReadOnlyList<SchemaModel> schemas,
        string? declaredErrorBodies,
        string modelsNamespace,
        string specFileName
    )
    {
        var result = new List<ResponseSchemaModel>();

        foreach (var success in operation.SuccessResponses)
        {
            result.Add(
                new ResponseSchemaModel(
                    success.StatusCode,
                    SpecSchemaWriter.DescriptionFor(success.Description, success.StatusCode),
                    success.IsArray
                        ? SpecSchemaWriter.ForArrayOf(success.ArrayItemsRef, schemas)
                        // A success the contract types without naming - text/plain's string - still
                        // has a schema; publishing the status with no content told a client to read
                        // nothing from a response that carries the body.
                        : SpecSchemaWriter.ForRef(success.Ref, schemas)
                            ?? SpecSchemaWriter.ForScalar(success.Type, success.Format)
                )
                {
                    Headers = success.Headers,
                }
            );
        }

        foreach (var error in operation.ErrorResponses)
        {
            result.Add(
                new ResponseSchemaModel(
                    error.StatusCode,
                    SpecSchemaWriter.DescriptionFor(error.Description, error.StatusCode),
                    SpecSchemaWriter.ForRef(error.Ref, schemas)
                )
                {
                    Headers = error.Headers,
                    DeclaredInstance = DeclaredInstance(
                        error,
                        declaredErrorBodies,
                        modelsNamespace,
                        specFileName
                    ),
                }
            );
        }

        return result;
    }
}
