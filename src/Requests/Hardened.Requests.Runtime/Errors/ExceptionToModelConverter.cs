using System.Text.Json;
using DependencyModules.Runtime.Attributes;
using Hardened.Requests.Abstract.Errors;
using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Abstract.Headers;
using Hardened.Requests.Abstract.Responses;
using Hardened.Requests.Abstract.Serializer;
using Hardened.Requests.Runtime.RateLimiting;
using Hardened.Requests.Runtime.Serializer;
using Hardened.Requests.Runtime.Validation;
using Microsoft.Extensions.DependencyInjection;

namespace Hardened.Requests.Runtime.Errors;

[SingletonService(Using = RegistrationType.Try)]
public class ExceptionToModelConverter : IExceptionToModelConverter
{
    public (int, object) ConvertExceptionToModel(IExecutionContext context, Exception exp)
    {
        // Both routes to a validation failure land here. The filter throws Hardened's exception,
        // which is a BadRequestException; a handler calling ValidateAndThrow itself throws
        // ValidationModules'. One mapper, rather than two shapes that agree by duplication - which
        // is what that type's own documentation asks a framework to do.
        var validationResult = exp switch
        {
            ValidationException hardened => hardened.ValidationResult,
            ValidationModules.ValidationException validationModules => validationModules.Result,
            _ => null,
        };

        if (validationResult != null)
        {
            // The declared status, where the contract declared one. Arm C published a 422 and was
            // answered 400; the declared status was wired to nothing.
            var validationStatus = context.HandlerInfo?.ValidationErrorStatus ?? 400;

            var errorModel = new RequestValidationError
            {
                Status = validationStatus,
                Detail = exp.Message,
                Errors = validationResult
                    .Errors.Select(e => new RequestValidationFieldError
                    {
                        Field = e.Field,
                        Code = e.Code,
                        Message = e.Message,
                    })
                    .ToList(),
            };

            // The body the operation declares at that status, where it declares one. The
            // document publishes that body there and not this envelope, so a generated client reads
            // the declared shape, with the field errors in whichever member of it can carry them.
            return (validationStatus, DeclaredValidation(context, errorModel) ?? errorModel);
        }

        // An exception that names its own status, which is how a specification's declared error
        // responses reach the wire. Checked before the type-based classification below, because a
        // declared 404 is more specific than "not a BadRequestException, so 500".
        //
        // Matched on the interface rather than on StatusCodeException, so that a status carrying a
        // header - a 401 and its WWW-Authenticate challenge - gets to add one. The body still comes
        // from StatusCodeException.Value when the exception is one, which keeps a declared payload
        // working exactly as it did.
        if (exp is IStatusCodeException statusCodeException)
        {
            statusCodeException.ApplyHeaders(context.Response.Headers);

            var ownValue = exp is StatusCodeException { Value: { } value }
                ? Converted(context, statusCodeException.StatusCode, value)
                : null;

            // The 406 is the one refusal the framework raises with a body of its own, naming what
            // the operation produces. A body the operation declares for 406 still wins over it.
            var declaredValue =
                exp is NotAcceptableException
                    ? Declared(context, statusCodeException.StatusCode) ?? ownValue
                    : ownValue;

            // The body the operation declared for that status, where the exception carried none.
            //
            // A refusal the pipeline raises rather than the handler has no body it could carry:
            // AuthorizationException is a StatusCodeException built with value: null, so a
            // contract-first application whose document declares a Problem for its 401 answered
            // {"type":"AuthorizationException",...} instead - an undescribed shape at a described
            // status, and a generated client has a typed branch for the declared body and none for
            // that one. The same place the declared validation status is read from, and for the
            // same reason: only the handler knows what its own contract promised.
            declaredValue ??= Declared(context, statusCodeException.StatusCode);

            return (
                statusCodeException.StatusCode,
                declaredValue ?? ErrorModel.For(statusCodeException.StatusCode, exp.Message)
            );
        }

        // A host's own refusal of a request it could not read, which only the host can name: a body
        // over Kestrel's limit answered 500 here, with the message the host wrote for the caller
        // in the log instead. The body keeps that message, because it describes the request.
        if (HostStatus(context, exp) is { } hostStatus)
        {
            return (
                hostStatus,
                Declared(context, hostStatus) ?? ErrorModel.For(hostStatus, exp.Message)
            );
        }

        // A body the caller sent that this service cannot read. System.Text.Json raises it for
        // malformed JSON, and the generated converters raise it deliberately to name a value the
        // specification does not declare - "'cooking' is not a value Genre declares."
        //
        // Every other bad value in the same body already answers 400 with a field-level error list;
        // this one answered 500, which told a client its own typo was a server fault. Shaped as a
        // validation error rather than an ErrorModel so one malformed field reads the same however
        // it was caught.
        //
        // Under the operation's declared validation status for that same reason. An operation
        // declaring 422 answered 422 from its filter and 400 from its deserializer - one refusal
        // split across two statuses by which layer happened to catch the value, and the 400 was
        // absent from the document the operation published.
        if (exp is JsonException jsonException)
        {
            var bodyStatus = context.HandlerInfo?.ValidationErrorStatus ?? 400;
            var bodyError = BodyReadError(jsonException, BodyField(context), bodyStatus);

            return (bodyStatus, DeclaredValidation(context, bodyError) ?? bodyError);
        }

        // A cancellation on a handler something bounded, which is what a deadline expiring looks
        // like from here.
        //
        // Gated on a resolved policy rather than answered for every OperationCanceledException,
        // because a handler nothing bounds has no deadline to have missed: whatever cancelled it
        // was the host or the handler's own code, and calling that a gateway timeout would be the
        // framework describing something it did not do. ASP.NET Core draws the line in the same
        // place - its RequestTimeoutOptions.DefaultPolicy is null until an application sets one,
        // and its middleware answers only for endpoints a policy covers. An unbounded handler's
        // cancellation therefore falls through to the server fault below, exactly as it did before
        // timeouts existed.
        //
        // The status comes from here rather than from TimeoutFilter because the filter cannot
        // write it. IOFilter sits at FilterOrder.Serialization, which is inside the filter's span:
        // by the time the timeout filter regains control, ExceptionResponseSerializer has already
        // assigned a status, logged the failure and written the body. One place decides a status,
        // and this is it.
        //
        // Read off the handler rather than scanned out of its metadata. The cascade has already
        // resolved which of the operation, its class, its assembly, the entry point's default and
        // any convention applies, so this is the same budget the filter enforced - including for
        // the rungs that are on no attribute the handler carries.
        //
        // A caller who hung up on a bounded handler cancels the same linked token and arrives here
        // identically, so a disconnect reads as the deadline's status too. Nobody receives that
        // response either way, and TimeoutFilter counts the distinction as a metric, where it is
        // free.
        if (exp is OperationCanceledException && context.HandlerInfo?.Timeout is { } declared)
        {
            if (declared is { RetryAfterSeconds: > 0 })
            {
                context.Response.Headers[KnownHeaders.RetryAfter] = RetryAfter.HeaderValue(
                    TimeSpan.FromSeconds(declared.RetryAfterSeconds)
                );
            }

            return (
                declared.Status,
                Declared(context, declared.Status)
                    ?? ErrorModel.For(
                        declared.Status,
                        "The server did not finish this request in time."
                    )
            );
        }

        // Client errors are identified by type, not by the shape of the type's name.
        //
        // This previously matched any exception whose name contained "Validation" or "Bad",
        // which classified unrelated types - a BadgeNotFoundException became a 400 - while
        // missing any client error that happened not to be named that way.
        //
        // To have an exception treated as a client error, derive it from
        // BadRequestException.
        //
        // A FormatException is not one by itself. int.Parse, Guid.Parse and Convert throw it about
        // any value a handler parses, wherever that value came from, and its message can quote it.
        // One thrown while the request is bound arrives here as a BadRequestException, because the
        // binding filters wrap it.
        if (exp is BadRequestException)
        {
            // The message is kept here and dropped below, which is the whole distinction: these are
            // raised about the caller's own request, by code that chose the wording for them.
            return (400, Declared(context, 400) ?? ErrorModel.For(400, exp.Message));
        }

        // Nothing about the exception reaches the caller.
        //
        // This used to answer with the type's name and its message verbatim, and a test pinned that
        // - using "connection string 'Server=db;Password=hunter2' failed" as its example, so the
        // hazard was understood at the time and left for a deliberate decision. This is it. An
        // unhandled exception is a server fault; its message was written for whoever is reading the
        // logs, not for whoever made the request, and it is the one message here nobody chose with a
        // caller in mind.
        //
        // Nothing is lost: IRequestLogger.RequestFailed logs a server fault with its stack, method
        // and path at Error, which is where it belongs.
        return (500, Declared(context, 500) ?? ServerError);
    }

    /// <summary>
    /// The body the handler's operation declares for <paramref name="statusCode"/>, or null.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One instance per (schema, status) for the life of the process, holding the status and its
    /// reason phrase and nothing about the request - which is what makes sharing it safe, and what
    /// keeps a refusal from revealing why it refused. A handler with more to say throws the
    /// generated exception type, which carries a body it wrote.
    /// </para>
    /// <para>
    /// Every refusal the framework raises itself reads it: authorization, a rate limit, a body over
    /// its limit, validation, a malformed body, a deadline, the 406 and an unhandled fault. The
    /// document publishes the declared body at a declared status and not the framework's shape, so
    /// a refusal that sent the framework's shape there was a body the document did not describe. A
    /// contract's instances are generated from its schemas; a code-first handler's are the
    /// <c>Default</c> of each problem record its response set or <c>[Throws&lt;T&gt;]</c> names.
    /// </para>
    /// </remarks>
    private static object? Declared(IExecutionContext context, int statusCode) =>
        context.HandlerInfo is { } handlerInfo
        && handlerInfo.DeclaredErrorBodies.TryGetValue(statusCode, out var body)
            ? body
            : null;

    /// <summary>
    /// The body the operation declares at <paramref name="error"/>'s status, holding its field
    /// errors where that body has a member for them, or null where the operation declares none.
    /// </summary>
    /// <remarks>
    /// The status's conversion takes a <see cref="RequestValidationError"/> where the declared
    /// body has an <c>errors</c> array or map, a <c>detail</c>, or a Smithy error's
    /// <c>message</c>. A body with none of them has no conversion for it, and the shared instance
    /// is sent, as it is for every other refusal at that status.
    /// </remarks>
    private static object? DeclaredValidation(
        IExecutionContext context,
        RequestValidationError error
    ) =>
        context.HandlerInfo is { } handlerInfo
        && handlerInfo.DeclaredErrorConversions.TryGetValue(error.Status, out var convert)
        && convert(error) is { } converted
            ? converted
            : Declared(context, error.Status);

    /// <summary>
    /// A thrown body as the one the operation declares for <paramref name="statusCode"/>, where it
    /// is the framework's record for that status and the declared body can be built from it.
    /// </summary>
    /// <remarks>
    /// Response mode converts a returned <c>NotFound</c> into the body the contract declares at 404.
    /// This is the same conversion for a thrown one, so the body sent is the one the document
    /// describes at that status. Any other body is sent as it was thrown.
    /// </remarks>
    private static object Converted(IExecutionContext context, int statusCode, object value) =>
        context.HandlerInfo is { } handlerInfo
        && handlerInfo.DeclaredErrorConversions.TryGetValue(statusCode, out var convert)
        && convert(value) is { } converted
            ? converted
            : value;

    /// <summary>
    /// The whole of what a caller learns from an unhandled exception.
    /// </summary>
    /// <remarks>
    /// Shared rather than constructed per request - it holds nothing about the request, which is
    /// the point of it.
    /// </remarks>
    private static readonly ErrorModel ServerError = ErrorModel.For(
        500,
        "The server could not complete this request."
    );

    /// <summary>
    /// A body that could not be read, as the same field-level shape a failed constraint produces.
    /// </summary>
    /// <remarks>
    /// The message is the exception's, because a <c>JsonException</c> describes the caller's own
    /// payload - which is what a 400 is for, and what every constraint message in the same list
    /// already does. Its trailing <c>Path: $.x | LineNumber: 0 | ...</c> is dropped, since the path
    /// is the field rather than prose.
    /// </remarks>
    private static RequestValidationError BodyReadError(
        JsonException exception,
        string body,
        int status
    ) => new() { Status = status, Errors = BodyReadErrors(exception, body) };

    /// <summary>
    /// The field errors for a body that could not be read, under <paramref name="body"/>.
    /// </summary>
    /// <remarks>
    /// Also how the request deserializer reports each undeclared enum value it reads past, so a
    /// value reported beside other errors reads as it does alone.
    /// </remarks>
    internal static List<RequestValidationFieldError> BodyReadErrors(
        JsonException exception,
        string body
    ) =>
        MissingMembers(exception, body)
        ??
        [
            EmptyBody(exception)
                ? new RequestValidationFieldError
                {
                    Field = body,
                    Code = "required",
                    Message = body + " is required.",
                }
                : new RequestValidationFieldError
                {
                    Field = NotWellFormed(exception)
                        ? body
                        : FieldFrom(NonNullableMember.PathOf(exception), body),
                    Code = "invalid",
                    Message = Readable(WithoutPositionSuffix(exception.Message)),
                },
        ];

    /// <summary>
    /// The status a registered <see cref="IExceptionStatusReader"/> puts on the exception, or null.
    /// </summary>
    /// <remarks>
    /// Resolved on the failure path only, so a request that succeeds pays nothing for it.
    /// </remarks>
    private static int? HostStatus(IExecutionContext context, Exception exp)
    {
        var readers = context.RootServiceProvider.GetService<IEnumerable<IExceptionStatusReader>>();

        if (readers == null)
        {
            return null;
        }

        foreach (var reader in readers)
        {
            // One level down as well, for a deserializer that wraps what its stream threw.
            if (
                (
                    reader.StatusOf(exp)
                    ?? (exp.InnerException is { } inner ? reader.StatusOf(inner) : null)
                ) is
                { } status
            )
            {
                return status;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the payload is not JSON at all, as opposed to JSON the model could not take.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The difference decides whose name goes on the error. A value the reader understood and could
    /// not convert has a path that <em>is</em> the field at fault - <c>$.weightKg</c> for
    /// <c>"heavy"</c> against an <c>int</c> - and naming it is the whole use of the answer. A
    /// document that does not parse has a path too, and it means something else entirely: wherever
    /// the reader had got to when the text ran out. <c>{"accountId":</c> reported
    /// <c>body.accountId</c>, and <c>accountId</c> is not at fault - the caller's JSON is.
    /// </para>
    /// <para>
    /// Read off the inner exception rather than the message. System.Text.Json wraps a reader
    /// failure in its own <c>JsonReaderException</c> and a converter failure in a
    /// <c>FormatException</c> or nothing at all, so the type is the signal and the prose is not. It
    /// is still a dependency on an internal name, which is what
    /// <c>MalformedBodyMessageTests</c> is for: an SDK that changes it fails a test here rather
    /// than silently mis-naming a field in production.
    /// </para>
    /// </remarks>
    private static bool NotWellFormed(JsonException exception) =>
        exception.InnerException?.GetType().Name == "JsonReaderException";

    /// <summary>
    /// Whether the caller sent no body at all.
    /// </summary>
    /// <remarks>
    /// An empty payload is not malformed JSON, it is the absence of one, and a caller told
    /// <c>"The input does not contain any JSON tokens. Expected the input to start with a valid
    /// JSON token, when isFinalBlock is true."</c> has been handed the reader's diagnostics rather
    /// than an answer. It is the same thing a literal <c>null</c> body is - see
    /// <c>RequestBody.Required</c>, which produces this error's twin from the binder - so it is
    /// reported the same way.
    /// </remarks>
    private static bool EmptyBody(JsonException exception) =>
        NotWellFormed(exception)
        && exception.Message.StartsWith(
            "The input does not contain any JSON tokens",
            StringComparison.Ordinal
        );

    /// <summary>
    /// The prefix a body field is reported under: the handler's own parameter identifier, which is
    /// what the generated validators use. "body" only where nothing says otherwise.
    /// </summary>
    internal static string BodyField(IExecutionContext context)
    {
        var name = context.HandlerInfo?.BodyParameterName;

        return string.IsNullOrEmpty(name) ? "body" : name!;
    }

    /// <summary>
    /// The members a required-member failure names, as the errors <c>[Required]</c> would have
    /// produced - or null where this is some other <c>JsonException</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why the deserializer reports this at all.</b> A required member of a value type carries no
    /// <c>[Required]</c>: the validation generator emits <c>value.x is null</c>, which is CS0037
    /// against an <c>int</c>, so the constraint is suppressed and the validator never sees the
    /// absence. <c>JsonTypeInfoEmitter</c> marks those members required on the deserializer instead,
    /// and this is where the answer is shaped. Without it, an omitted enum silently became its first
    /// declared member and the API answered 201 with a value the caller never sent.
    /// </para>
    /// <para>
    /// <b>Indistinguishable from the validator's own answer, deliberately.</b> Same field spelling,
    /// same <c>required</c> code, same <c>"{member} is required."</c> wording - so which layer caught
    /// a missing member is this framework's business and not the caller's. System.Text.Json
    /// aggregates, listing every member it missed, so the list is complete rather than first-only.
    /// </para>
    /// <para>
    /// <b>Read from the message, which is the part worth being uneasy about.</b> There is no typed
    /// exception for this and no structured member list on <c>JsonException</c>; the path is
    /// <c>$</c>, because the object rather than any one member is what failed. So the shape is
    /// matched conservatively and anything unrecognised falls through to the general branch above -
    /// a caller gets a less precise 400, never a wrong one. <c>MissingRequiredMembersMessageTests</c>
    /// pins the .NET behaviour, so an SDK that changes the wording fails a test here rather than
    /// silently degrading in production.
    /// </para>
    /// </remarks>
    private static List<RequestValidationFieldError>? MissingMembers(
        JsonException exception,
        string body
    )
    {
        const string prefix = "JSON deserialization for type ";
        const string marker = "missing required properties";

        var message = exception.Message;

        if (
            !message.StartsWith(prefix, StringComparison.Ordinal)
            || message.IndexOf(marker, StringComparison.Ordinal) == -1
        )
        {
            return null;
        }

        var listStart = message.IndexOf(
            ": ",
            message.IndexOf(marker, StringComparison.Ordinal),
            StringComparison.Ordinal
        );

        if (listStart == -1)
        {
            return null;
        }

        var errors = new List<RequestValidationFieldError>();

        // The list System.Text.Json writes joins with the current culture's list separator - a
        // comma only on most machines - quotes each member, and ends the sentence with a period.
        // Splitting on a literal comma and keeping the decoration is what produced the trial's
        // `body.'code'.` field. Every piece of dressing comes off before the member is a field.
        var separator = System.Globalization.CultureInfo.CurrentCulture.TextInfo.ListSeparator;

        var names =
            separator == ","
                ? message.Substring(listStart + 2).Split(',')
                : message.Substring(listStart + 2).Split([separator, ","], StringSplitOptions.None);

        foreach (var name in names)
        {
            var member = name.Trim().TrimEnd('.').Trim('\'', '"');

            if (member.Length == 0)
            {
                continue;
            }

            errors.Add(
                new RequestValidationFieldError
                {
                    // The object that was missing it, not the body: a member of an array element is
                    // body.lines[0].sku, which is the path a validator reports and the only one a
                    // caller with fifty lines can act on. The exception's Path is that object -
                    // $.lines[0] - and $ for the body itself.
                    Field = FieldFrom(NonNullableMember.PathOf(exception), body) + "." + member,
                    Code = "required",
                    // The member, not the path, which is what ValidationModules puts in this sentence:
                    // the field is already carried beside it, and repeating the prefix read as though
                    // the caller had sent a member called "body.sku".
                    Message = member + " is required.",
                }
            );
        }

        return errors.Count == 0 ? null : errors;
    }

    /// <summary>
    /// <c>$.genre</c>, as <c>body.genre</c> - the spelling the constraint validators use, under
    /// the handler's own parameter identifier.
    /// </summary>
    private static string FieldFrom(string? path, string body)
    {
        if (string.IsNullOrEmpty(path) || path == "$")
        {
            return body;
        }

        return path!.StartsWith("$.", StringComparison.Ordinal)
            ? body + "." + path.Substring(2)
            : body + path.Substring(1);
    }

    /// <summary>
    /// The reader's sentence about a value it could not convert, in the caller's terms.
    /// </summary>
    /// <remarks>
    /// "The JSON value could not be converted to System.Int32." names a .NET type the caller has
    /// never seen. The field is named beside the message, so what the caller needs is what kind of
    /// value goes there. A converter's own sentence, such as a generated enum's
    /// "'cooking' is not a value Genre declares.", is kept as written.
    /// </remarks>
    private static string Readable(string message)
    {
        const string prefix = "The JSON value could not be converted to ";

        if (
            !message.StartsWith(prefix, StringComparison.Ordinal)
            || !message.EndsWith(".", StringComparison.Ordinal)
        )
        {
            return message;
        }

        return "The value is not "
            + Kind(message.Substring(prefix.Length, message.Length - prefix.Length - 1))
            + ".";
    }

    private static string Kind(string type) =>
        type switch
        {
            "System.Byte"
            or "System.SByte"
            or "System.Int16"
            or "System.UInt16"
            or "System.Int32"
            or "System.UInt32"
            or "System.Int64"
            or "System.UInt64" => "an integer this field can hold",
            "System.Single" or "System.Double" or "System.Decimal" =>
                "a number this field can hold",
            "System.Boolean" => "true or false",
            "System.String" => "a string",
            "System.Guid" => "a UUID",
            "System.DateTime" or "System.DateTimeOffset" =>
                "an RFC 3339 date-time, such as 2030-01-01T00:00:00Z",
            "System.DateOnly" => "a date in the form YYYY-MM-DD",
            "System.TimeOnly" => "a time in the form HH:MM:SS",
            "System.TimeSpan" => "a duration in the form HH:MM:SS",
            _ when type.EndsWith("[]", StringComparison.Ordinal)
                    || type.StartsWith("System.Collections.", StringComparison.Ordinal) =>
                "an array",
            _ => "of the type this field takes",
        };

    private static string WithoutPositionSuffix(string message)
    {
        var marker = message.IndexOf(" Path: ", StringComparison.Ordinal);

        return marker == -1 ? message : message.Substring(0, marker);
    }
}
