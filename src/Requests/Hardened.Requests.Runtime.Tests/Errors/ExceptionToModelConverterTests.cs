using System.Text.Json;
using Hardened.Requests.Abstract.Errors;
using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Abstract.Headers;
using Hardened.Requests.Runtime.Errors;
using Hardened.Requests.Runtime.Execution;
using Hardened.Requests.Runtime.Filters;
using Hardened.Requests.Runtime.Forms;
using Hardened.Requests.Runtime.Validation;
using Microsoft.Extensions.Primitives;
using NSubstitute;
using Xunit;

namespace Hardened.Requests.Runtime.Tests.Errors;

/// <summary>
/// This converter decides both the status code a caller sees and how much of the
/// exception is echoed back to them, so its mapping is worth pinning precisely.
/// </summary>
public class ExceptionToModelConverterTests
{
    private static readonly ExceptionToModelConverter Converter = new();

    /// <summary>
    /// Carries a real header dictionary, because an exception that names its own status may also
    /// name headers to send with it.
    /// </summary>
    /// <param name="validationErrorStatus">
    /// The status the operation's contract declared for validation failures, or null for an
    /// operation that declared none.
    /// </param>
    private static IExecutionContext Context(
        int? validationErrorStatus = null,
        IReadOnlyDictionary<int, object>? declaredErrorBodies = null,
        IReadOnlyDictionary<int, Func<object, object?>>? declaredErrorConversions = null
    )
    {
        var response = Substitute.For<IExecutionResponse>();
        response.Headers.Returns(new Dictionary<string, StringValues>());

        var context = Substitute.For<IExecutionContext>();
        context.Response.Returns(response);

        if (
            validationErrorStatus != null
            || declaredErrorBodies != null
            || declaredErrorConversions != null
        )
        {
            // The type the pipeline carries, rather than a substitute: ValidationErrorStatus is a
            // default interface member, and a stub for it would prove the stub works.
            context.HandlerInfo.Returns(
                new ExecutionRequestHandlerInfo(
                    "/events",
                    "POST",
                    typeof(ExceptionToModelConverterTests),
                    "Handle",
                    validationErrorStatus: validationErrorStatus,
                    declaredErrorBodies: declaredErrorBodies,
                    declaredErrorConversions: declaredErrorConversions
                )
            );
        }

        return context;
    }

    private sealed class TooLarge : Exception
    {
        public TooLarge()
            : base("Request body too large.") { }
    }

    /// <summary>What a host registers to name its own refusal.</summary>
    private sealed class TooLargeReader : IExceptionStatusReader
    {
        public int? StatusOf(Exception exception) => exception is TooLarge ? 413 : null;
    }

    private static IExecutionContext WithReader()
    {
        var context = Context();
        var provider = Substitute.For<IServiceProvider>();

        provider
            .GetService(typeof(IEnumerable<IExceptionStatusReader>))
            .Returns(new IExceptionStatusReader[] { new TooLargeReader() });
        context.RootServiceProvider.Returns(provider);

        return context;
    }

    /// <summary>
    /// A body over Kestrel's limit is refused by Kestrel's own exception, which the converter
    /// cannot name, so it answered 500. The host's reader names it, and the message stays, because
    /// it describes the request.
    /// </summary>
    [VerifyTest]
    public void AHostsRefusalAnswersTheStatusItsReaderNames()
    {
        var (status, model) = Converter.ConvertExceptionToModel(WithReader(), new TooLarge());

        Assert.Equal(413, status);

        var error = Assert.IsType<ErrorModel>(model);

        Assert.Equal("urn:hardened:problem:content-too-large", error.Type);
        Assert.Equal("Request body too large.", error.Detail);
    }

    [VerifyTest]
    public void AHostsRefusalWrappedByADeserializerIsFound()
    {
        var (status, _) = Converter.ConvertExceptionToModel(
            WithReader(),
            new JsonException("The body could not be read.", new TooLarge())
        );

        Assert.Equal(413, status);
    }

    [VerifyTest]
    public void AnExceptionNoReaderKnowsIsStillAServerFault()
    {
        var (status, _) = Converter.ConvertExceptionToModel(
            WithReader(),
            new InvalidOperationException("broken")
        );

        Assert.Equal(500, status);
    }

    [VerifyTest]
    public void ValidationExceptionMapsTo400WithFieldErrors()
    {
        var result = ValidationModules.ValidationResult.FromErrors(
            new[]
            {
                new ValidationModules.ValidationError("email", "Required", "email is required"),
                new ValidationModules.ValidationError(
                    "age",
                    "Range",
                    "age must be between 0 and 120"
                ),
            }
        );

        var (status, model) = Converter.ConvertExceptionToModel(
            Context(),
            new ValidationException(result)
        );

        Assert.Equal(400, status);

        var validationError = Assert.IsType<RequestValidationError>(model);
        Assert.Equal(RequestValidationError.ProblemType, validationError.Type);
        Assert.Equal("Request Validation Failed", validationError.Title);
        Assert.Equal(400, validationError.Status);
        Assert.Equal(2, validationError.Errors.Count);

        Assert.Equal("email", validationError.Errors[0].Field);
        Assert.Equal("Required", validationError.Errors[0].Code);
        Assert.Equal("email is required", validationError.Errors[0].Message);

        Assert.Equal("age", validationError.Errors[1].Field);
        Assert.Equal("Range", validationError.Errors[1].Code);
    }

    [VerifyTest]
    public void ValidationExceptionWithNoErrorsStillMapsTo400()
    {
        var (status, model) = Converter.ConvertExceptionToModel(
            Context(),
            new ValidationException(ValidationModules.ValidationResult.Valid)
        );

        Assert.Equal(400, status);
        Assert.Empty(Assert.IsType<RequestValidationError>(model).Errors);
    }

    /// <summary>
    /// A handler that validates by hand throws ValidationModules' exception rather than Hardened's,
    /// and has to reach the same response - one mapper, not two shapes agreeing by duplication.
    /// </summary>
    [VerifyTest]
    public void ValidationModulesValidationExceptionMapsTo400WithFieldErrors()
    {
        var result = ValidationModules.ValidationResult.FromErrors(
            new[] { new ValidationModules.ValidationError("sku", "pattern", "sku is malformed") }
        );

        var (status, model) = Converter.ConvertExceptionToModel(
            Context(),
            new ValidationModules.ValidationException(result)
        );

        Assert.Equal(400, status);

        var validationError = Assert.IsType<RequestValidationError>(model);
        Assert.Equal(RequestValidationError.ProblemType, validationError.Type);

        var fieldError = Assert.Single(validationError.Errors);
        Assert.Equal("sku", fieldError.Field);
        Assert.Equal("pattern", fieldError.Code);
    }

    /// <summary>
    /// A <c>FormatException</c> that reaches the converter came from a handler's own parsing, and
    /// its message can quote the value it could not parse.
    /// </summary>
    /// <remarks>
    /// One thrown while the request is bound arrives as a <c>BadRequestException</c> instead,
    /// which the binding filters' tests cover.
    /// </remarks>
    [VerifyTest]
    public void AFormatExceptionIsAServerError()
    {
        var (status, model) = Converter.ConvertExceptionToModel(
            Context(),
            new FormatException("The input string 'internal-7' was not in a correct format.")
        );

        Assert.Equal(500, status);
        var error = Assert.IsType<ErrorModel>(model);
        Assert.Equal("urn:hardened:problem:internal-server-error", error.Type);
        Assert.DoesNotContain("internal-7", error.Detail);
    }

    /// <summary>What the binding filters make of a <c>FormatException</c> keeps its message.</summary>
    [VerifyTest]
    public void AFormatExceptionFromBindingKeepsItsMessage()
    {
        var (status, model) = Converter.ConvertExceptionToModel(
            Context(),
            new BadRequestException("not a number", new FormatException("not a number"))
        );

        Assert.Equal(400, status);
        var error = Assert.IsType<ErrorModel>(model);
        Assert.Equal("urn:hardened:problem:bad-request", error.Type);
        Assert.Equal("not a number", error.Detail);
    }

    [VerifyTest]
    public void BadRequestExceptionMapsTo400()
    {
        var (status, _) = Converter.ConvertExceptionToModel(
            Context(),
            new BadRequestException("malformed")
        );

        Assert.Equal(400, status);
    }

    [VerifyTest]
    public void UnrecognisedExceptionMapsTo500()
    {
        var (status, model) = Converter.ConvertExceptionToModel(
            Context(),
            new InvalidOperationException("something went wrong")
        );

        Assert.Equal(500, status);
        var error = Assert.IsType<ErrorModel>(model);
        Assert.Equal("urn:hardened:problem:internal-server-error", error.Type);
        Assert.DoesNotContain("something went wrong", error.Detail);
    }

    private class CustomValidationProblemException : Exception
    {
        public CustomValidationProblemException()
            : base("custom") { }
    }

    private class BadgeNotFoundException : Exception
    {
        public BadgeNotFoundException()
            : base("no badge") { }
    }

    private class TenantMismatchException : BadRequestException
    {
        public TenantMismatchException()
            : base("tenant does not match") { }
    }

    /// <summary>
    /// Classification is by type, not by the shape of the name. A type merely named for
    /// validation, without deriving from BadRequestException, is not a client error.
    /// </summary>
    [VerifyTest]
    public void ExceptionMerelyNamedForValidationIsNotAClientError()
    {
        var (status, _) = Converter.ConvertExceptionToModel(
            Context(),
            new CustomValidationProblemException()
        );

        Assert.Equal(500, status);
    }

    /// <summary>
    /// The case that motivated the change: substring matching on "Bad" classified
    /// BadgeNotFoundException - an unrelated type - as a client error.
    /// </summary>
    [VerifyTest]
    public void UnrelatedNameContainingBadIsNotAClientError()
    {
        var (status, _) = Converter.ConvertExceptionToModel(
            Context(),
            new BadgeNotFoundException()
        );

        Assert.Equal(500, status);
    }

    /// <summary>
    /// The supported way to have an exception treated as a client error: derive it from
    /// BadRequestException. The name is irrelevant.
    /// </summary>
    [VerifyTest]
    public void DerivingFromBadRequestExceptionMakesItAClientError()
    {
        var (status, model) = Converter.ConvertExceptionToModel(
            Context(),
            new TenantMismatchException()
        );

        Assert.Equal(400, status);
        Assert.Equal("urn:hardened:problem:bad-request", Assert.IsType<ErrorModel>(model).Type);
    }

    /// <summary>
    /// BadContentEncodingException is raised when a client sends a Content-Encoding the request
    /// filter does not decode. It reached 400 first by having "Bad" in its name, then by deriving
    /// from BadRequestException; it is now the 415 RFC 9110 specifies, carrying the codings the
    /// server does accept, which only a status-carrying exception can write.
    /// </summary>
    [VerifyTest]
    public void UnsupportedContentEncodingIsA415NamingWhatIsAccepted()
    {
        var context = Context();

        var (status, _) = Converter.ConvertExceptionToModel(
            context,
            new BadContentEncodingException("deflate")
        );

        Assert.Equal(415, status);
        Assert.Equal("gzip, br", context.Response.Headers["Accept-Encoding"].ToString());
    }

    /// <summary>
    /// Nothing about an unrecognised exception reaches the caller - not its message, not its type.
    /// </summary>
    /// <remarks>
    /// The inverse of this assertion used to stand here, pinning the verbatim echo "so that a
    /// change to message handling is a deliberate decision", and using this same connection string
    /// as its example. The hazard was understood and left open; this is the decision. The exception
    /// still reaches <c>IRequestLogger.RequestFailed</c> in full, which is where an operator reads
    /// it.
    /// </remarks>
    [VerifyTest]
    public void UnrecognisedExceptionTellsTheCallerNothingAboutItself()
    {
        var (status, model) = Converter.ConvertExceptionToModel(
            Context(),
            new Exception("connection string 'Server=db;Password=hunter2' failed")
        );

        var error = Assert.IsType<ErrorModel>(model);

        Assert.Equal(500, status);
        Assert.DoesNotContain("hunter2", error.Detail);
        Assert.DoesNotContain("Server=db", error.Detail);
        Assert.Equal("urn:hardened:problem:internal-server-error", error.Type);
    }

    /// <summary>
    /// A body the caller sent that could not be read is the caller's error, not the server's.
    /// </summary>
    /// <remarks>
    /// The generated enum and union converters diagnose an undeclared value precisely and raise
    /// <c>JsonException</c> to say so. Every other bad value in the same body - a too-short string,
    /// a number below its minimum - already answered 400 with a field-level list; this one answered
    /// 500 and echoed the exception text, so a client typo read as a server fault.
    /// </remarks>
    [VerifyTest]
    public void UnreadableRequestBodyMapsTo400()
    {
        var (status, model) = Converter.ConvertExceptionToModel(
            Context(),
            new JsonException("'cooking' is not a value Genre declares.")
        );

        Assert.Equal(400, status);

        var validationError = Assert.IsType<RequestValidationError>(model);
        var field = Assert.Single(validationError.Errors);

        Assert.Equal(RequestValidationError.ProblemType, validationError.Type);
        Assert.Equal("body", field.Field);
        Assert.Equal("invalid", field.Code);
        Assert.Equal("'cooking' is not a value Genre declares.", field.Message);
    }

    /// <summary>
    /// System.Text.Json names the member it failed on; that becomes the field, as a validator would
    /// have spelled it.
    /// </summary>
    [VerifyTest]
    public void UnreadableRequestBodyNamesTheFieldFromTheJsonPath()
    {
        var exception = ThrownReading("{\"genre\":5}", "$.genre");

        var (_, model) = Converter.ConvertExceptionToModel(Context(), exception);

        var field = Assert.Single(Assert.IsType<RequestValidationError>(model).Errors);

        Assert.Equal("body.genre", field.Field);
    }

    /// <summary>
    /// The line and byte position System.Text.Json appends belong in the field, not in prose.
    /// </summary>
    [VerifyTest]
    public void UnreadableRequestBodyDropsThePositionSuffixFromTheMessage()
    {
        var exception = ThrownReading("{\"genre\":5}", "$.genre");

        var (_, model) = Converter.ConvertExceptionToModel(Context(), exception);

        var field = Assert.Single(Assert.IsType<RequestValidationError>(model).Errors);

        Assert.DoesNotContain("LineNumber", field.Message);
        Assert.DoesNotContain("BytePositionInLine", field.Message);
    }

    /// <summary>
    /// A real one from the serializer, so the shape of <c>Path</c> and <c>Message</c> is the
    /// runtime's rather than this test's idea of it.
    /// </summary>
    private static JsonException ThrownReading(string json, string expectedPath)
    {
        var exception = Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<PayloadWithAString>(json)
        );

        Assert.Equal(expectedPath, exception.Path);

        return exception;
    }

    /// <summary>
    /// A number where a string is declared, which is what raises a <c>JsonException</c> carrying a
    /// member path. The JSON name is spelled out so the path reads as a wire name would.
    /// </summary>
    private class PayloadWithAString
    {
        [System.Text.Json.Serialization.JsonPropertyName("genre")]
        public string Genre { get; set; } = "";
    }

    #region status and headers

    /// <summary>
    /// An exception naming a status it does not derive <see cref="StatusCodeException"/> for. Some
    /// statuses are not well-formed without a header - a 401 with no <c>WWW-Authenticate</c> tells a
    /// client to authenticate without saying how - and the interface is what lets one say so.
    /// </summary>
    private class ChallengeException : Exception, IStatusCodeException
    {
        public int StatusCode => 401;

        public void ApplyHeaders(IDictionary<string, StringValues> headers)
        {
            headers["WWW-Authenticate"] = "Bearer realm=\"pets\"";
        }
    }

    private class RetryLaterException : StatusCodeException
    {
        public RetryLaterException()
            : base(429, value: null, message: "slow down") { }

        public override void ApplyHeaders(IDictionary<string, StringValues> headers)
        {
            headers["Retry-After"] = "30";
        }
    }

    [VerifyTest]
    public void StatusCodeExceptionCarriesItsOwnStatus()
    {
        var (status, _) = Converter.ConvertExceptionToModel(
            Context(),
            new StatusCodeException(404)
        );

        Assert.Equal(404, status);
    }

    [VerifyTest]
    public void StatusCodeExceptionCarriesItsDeclaredBody()
    {
        var declared = new { Detail = "no such pet" };

        var (status, model) = Converter.ConvertExceptionToModel(
            Context(),
            new StatusCodeException(404, declared)
        );

        Assert.Equal(404, status);
        Assert.Same(declared, model);
    }

    /// <summary>
    /// Without a declared body the pipeline still answers with its usual error model, so an
    /// undocumented status produces a sensible response rather than an empty one.
    /// </summary>
    [VerifyTest]
    public void StatusCodeExceptionWithoutABodyFallsBackToTheErrorModel()
    {
        var (status, model) = Converter.ConvertExceptionToModel(
            Context(),
            new StatusCodeException(409, value: null, message: "already exists")
        );

        Assert.Equal(409, status);
        Assert.Equal("already exists", Assert.IsType<ErrorModel>(model).Detail);
    }

    /// <summary>
    /// A refusal with no body of its own answers the one the contract declared for that status.
    /// </summary>
    /// <remarks>
    /// The refusals the pipeline raises are the whole reason this exists.
    /// <c>AuthorizationException</c> is a <c>StatusCodeException</c> built with <c>value: null</c>,
    /// so an application whose document declares a <c>Problem</c> for its 401 answered the generic
    /// model instead - an undescribed shape at a described status.
    /// </remarks>
    [VerifyTest]
    public void ARefusalWithNoBodyAnswersTheDeclaredOne()
    {
        var declared = new { Title = "Unauthorized", Status = 401 };

        var (status, model) = Converter.ConvertExceptionToModel(
            Context(declaredErrorBodies: new Dictionary<int, object> { { 401, declared } }),
            new StatusCodeException(401, value: null, message: "authentication required")
        );

        Assert.Equal(401, status);
        Assert.Same(declared, model);
    }

    /// <summary>
    /// And a status the contract declared nothing for keeps the generic model.
    /// </summary>
    [VerifyTest]
    public void ARefusalAtAnUndeclaredStatusKeepsTheGenericModel()
    {
        var (status, model) = Converter.ConvertExceptionToModel(
            Context(
                declaredErrorBodies: new Dictionary<int, object>
                {
                    { 401, new { Title = "Unauthorized" } },
                }
            ),
            new StatusCodeException(403, value: null, message: "forbidden")
        );

        Assert.Equal(403, status);
        Assert.Equal("forbidden", Assert.IsType<ErrorModel>(model).Detail);
    }

    /// <summary>
    /// A record thrown at a status whose declared body can be built from it answers that body.
    /// </summary>
    /// <remarks>
    /// What a handler in throws mode writes as <c>throw new NotFound("pet", "...").AsException()</c>
    /// under a contract declaring its own 404 body. The conversion is the generated one; any
    /// function stands in for it here, because choosing the body is the generator's part.
    /// </remarks>
    [VerifyTest]
    public void AThrownRecordAnswersTheBodyDeclaredAtItsStatus()
    {
        var (status, model) = Converter.ConvertExceptionToModel(
            Context(declaredErrorConversions: Conversions),
            new StatusCodeException(404, new Thrown("No pet has id 7."))
        );

        Assert.Equal(404, status);
        Assert.Equal("No pet has id 7.", Assert.IsType<DeclaredBody>(model).Message);
    }

    /// <summary>
    /// A body the conversion does not recognise, such as the contract's own type already, goes out
    /// as it was thrown.
    /// </summary>
    [VerifyTest]
    public void AThrownBodyTheConversionDoesNotTakeIsSentAsThrown()
    {
        var own = new DeclaredBody("written by the handler");

        var (_, model) = Converter.ConvertExceptionToModel(
            Context(declaredErrorConversions: Conversions),
            new StatusCodeException(404, own)
        );

        Assert.Same(own, model);
    }

    /// <summary>And a record thrown at a status with no conversion goes out as it was thrown.</summary>
    [VerifyTest]
    public void AThrownRecordAtAStatusWithNoConversionIsSentAsThrown()
    {
        var thrown = new Thrown("taken");

        var (status, model) = Converter.ConvertExceptionToModel(
            Context(declaredErrorConversions: Conversions),
            new StatusCodeException(409, thrown)
        );

        Assert.Equal(409, status);
        Assert.Same(thrown, model);
    }

    /// <summary>
    /// A validation failure under a contract whose validation body can carry field errors answers
    /// that body with each of them in it.
    /// </summary>
    [VerifyTest]
    public void AValidationFailureFillsTheDeclaredBodysErrors()
    {
        var declared = new DeclaredBody("Bad Request");

        var (status, model) = Converter.ConvertExceptionToModel(
            Context(
                declaredErrorBodies: new Dictionary<int, object> { { 400, declared } },
                declaredErrorConversions: ValidationConversions(400)
            ),
            new ValidationException(ThreeFieldErrors())
        );

        Assert.Equal(400, status);
        Assert.Equal(["name", "code", "copies"], Assert.IsType<DeclaredValidation>(model).Fields);
    }

    /// <summary>At the 422 the contract declared, where its validation failures answer.</summary>
    [VerifyTest]
    public void AValidationFailureAtTheDeclaredStatusFillsThatStatussBody()
    {
        var (status, model) = Converter.ConvertExceptionToModel(
            Context(
                validationErrorStatus: 422,
                declaredErrorConversions: ValidationConversions(422)
            ),
            new ValidationModules.ValidationException(ThreeFieldErrors())
        );

        Assert.Equal(422, status);
        Assert.Equal(3, Assert.IsType<DeclaredValidation>(model).Fields.Length);
    }

    /// <summary>
    /// A conversion that does not take a validation error, such as a record-only one, leaves the
    /// shared declared body in place.
    /// </summary>
    [VerifyTest]
    public void AValidationFailureTheConversionDoesNotTakeAnswersTheDeclaredBody()
    {
        var declared = new DeclaredBody("Bad Request");

        var (_, model) = Converter.ConvertExceptionToModel(
            Context(
                declaredErrorBodies: new Dictionary<int, object> { { 400, declared } },
                declaredErrorConversions: new Dictionary<int, Func<object, object?>>
                {
                    {
                        400,
                        value => value is Thrown record ? new DeclaredBody(record.Detail) : null
                    },
                }
            ),
            new ValidationException(ThreeFieldErrors())
        );

        Assert.Same(declared, model);
    }

    /// <summary>A body the deserializer could not read reaches the declared body the same way.</summary>
    [VerifyTest]
    public void AnUnreadableBodyFillsTheDeclaredBodysErrors()
    {
        var (status, model) = Converter.ConvertExceptionToModel(
            Context(declaredErrorConversions: ValidationConversions(400)),
            new JsonException("'cooking' is not a value Genre declares.")
        );

        Assert.Equal(400, status);
        Assert.Equal(["body"], Assert.IsType<DeclaredValidation>(model).Fields);
    }

    private static ValidationModules.ValidationResult ThreeFieldErrors() =>
        ValidationModules.ValidationResult.FromErrors(
            new[]
            {
                new ValidationModules.ValidationError("name", "minLength", "name is too short."),
                new ValidationModules.ValidationError("code", "pattern", "code is malformed."),
                new ValidationModules.ValidationError("copies", "minimum", "copies is too few."),
            }
        );

    private static IReadOnlyDictionary<int, Func<object, object?>> ValidationConversions(
        int status
    ) =>
        new Dictionary<int, Func<object, object?>>
        {
            {
                status,
                value =>
                    value is RequestValidationError validation
                        ? new DeclaredValidation(
                            validation.Errors.Select(error => error.Field).ToArray()
                        )
                        : null
            },
        };

    private sealed record DeclaredValidation(string[] Fields);

    private sealed record Thrown(string Detail);

    private sealed record DeclaredBody(string Message);

    private static readonly IReadOnlyDictionary<int, Func<object, object?>> Conversions =
        new Dictionary<int, Func<object, object?>>
        {
            { 404, value => value is Thrown record ? new DeclaredBody(record.Detail) : null },
        };

    /// <summary>
    /// An implementation that predates the member reads as declaring nothing.
    /// </summary>
    /// <remarks>
    /// <c>DeclaredErrorBodies</c> is a default interface member for that reason, and this is the
    /// stub the default is for: an application's own <c>IExecutionRequestHandlerInfo</c>, compiled
    /// before the member existed, still loads and still answers.
    /// </remarks>
    [VerifyTest]
    public void AHandlerThatDeclaresNothingReadsAsEmpty()
    {
        // Through the interface, because the member is a default one: a call on the class would
        // not compile, which is the whole shape being pinned.
        IExecutionRequestHandlerInfo handlerInfo = new MinimalHandlerInfo();

        Assert.Empty(handlerInfo.DeclaredErrorBodies);
        Assert.Empty(handlerInfo.DeclaredErrorConversions);

        var context = Substitute.For<IExecutionContext>();
        var response = Substitute.For<IExecutionResponse>();

        response.Headers.Returns(new Dictionary<string, StringValues>());
        context.Response.Returns(response);
        context.HandlerInfo.Returns(handlerInfo);

        var (status, model) = Converter.ConvertExceptionToModel(
            context,
            new StatusCodeException(401, value: null, message: "authentication required")
        );

        Assert.Equal(401, status);
        Assert.Equal("authentication required", Assert.IsType<ErrorModel>(model).Detail);
    }

    /// <summary>An implementation of the interface that overrides none of its default members.</summary>
    private sealed class MinimalHandlerInfo : IExecutionRequestHandlerInfo
    {
        public string Path => "/secured";

        public string Method => "GET";

        public Type HandlerType => typeof(ExceptionToModelConverterTests);

        public string InvokeMethod => "Handle";

        public IReadOnlyList<IExecutionRequestParameter> Parameters { get; } =
            Array.Empty<IExecutionRequestParameter>();
    }

    /// <summary>
    /// Matched on the interface, not on the class. An exception implementing it directly - which is
    /// what an authentication package would ship rather than deriving from a type in another
    /// assembly - has to reach the same place.
    /// </summary>
    [VerifyTest]
    public void AnExceptionImplementingTheInterfaceDirectlyNamesItsStatus()
    {
        var (status, model) = Converter.ConvertExceptionToModel(
            Context(),
            new ChallengeException()
        );

        Assert.Equal(401, status);
        Assert.Equal("urn:hardened:problem:unauthorized", Assert.IsType<ErrorModel>(model).Type);
    }

    [VerifyTest]
    public void AnExceptionThatNamesAHeaderHasItAppliedToTheResponse()
    {
        var context = Context();

        Converter.ConvertExceptionToModel(context, new ChallengeException());

        Assert.Equal("Bearer realm=\"pets\"", context.Response.Headers["WWW-Authenticate"]);
    }

    [VerifyTest]
    public void DerivingFromStatusCodeExceptionAlsoGetsHeadersApplied()
    {
        var context = Context();

        var (status, _) = Converter.ConvertExceptionToModel(context, new RetryLaterException());

        Assert.Equal(429, status);
        Assert.Equal("30", context.Response.Headers["Retry-After"]);
    }

    /// <summary>
    /// Assigned rather than appended. A retried or forked request that produces the same failure
    /// twice must not send the challenge twice.
    /// </summary>
    [VerifyTest]
    public void ApplyingHeadersTwiceDoesNotDuplicateTheValue()
    {
        var context = Context();

        Converter.ConvertExceptionToModel(context, new ChallengeException());
        Converter.ConvertExceptionToModel(context, new ChallengeException());

        Assert.Equal(
            new StringValues("Bearer realm=\"pets\""),
            context.Response.Headers["WWW-Authenticate"]
        );
    }

    /// <summary>
    /// The default adds nothing. Most statuses need no header, and one appearing on a plain 404
    /// would be a surprise.
    /// </summary>
    [VerifyTest]
    public void AStatusCodeExceptionThatNamesNoHeaderAddsNone()
    {
        var context = Context();

        Converter.ConvertExceptionToModel(context, new StatusCodeException(404));

        Assert.Empty(context.Response.Headers);
    }

    /// <summary>
    /// A validation failure is still a 400 and still carries field errors. The status branch is
    /// checked after it, so adding the interface did not reorder the mapping.
    /// </summary>
    [VerifyTest]
    public void ValidationStillWinsOverTheStatusBranch()
    {
        var result = ValidationModules.ValidationResult.FromErrors(
            new[]
            {
                new ValidationModules.ValidationError("email", "Required", "email is required"),
            }
        );

        var (status, model) = Converter.ConvertExceptionToModel(
            Context(),
            new ValidationException(result)
        );

        Assert.Equal(400, status);
        Assert.IsType<RequestValidationError>(model);
    }

    #endregion

    #region the declared validation status

    /// <summary>
    /// An operation whose contract declares 422 for validation answers 422 from the deserializer,
    /// not only from the filter.
    /// </summary>
    /// <remarks>
    /// Two spec-first trial arms declared 422 and were answered 400 for an undeclared enum value,
    /// because this branch hardcoded the status the validation branch above it looks up. Which
    /// layer caught the value is not something a caller can see, so it cannot be something the
    /// status depends on - and the 400 it answered was absent from the document the operation
    /// published.
    /// </remarks>
    [VerifyTest]
    public void AnUndeclaredEnumValueAnswersTheDeclaredValidationStatus()
    {
        var (status, model) = Converter.ConvertExceptionToModel(
            Context(validationErrorStatus: 422),
            new JsonException("'cooking' is not a value Genre declares.")
        );

        Assert.Equal(422, status);
        Assert.IsType<RequestValidationError>(model);
    }

    /// <summary>
    /// Malformed JSON is the same refusal from the same layer, so it answers the same status.
    /// </summary>
    [VerifyTest]
    public void MalformedJsonAnswersTheDeclaredValidationStatus()
    {
        var (status, model) = Converter.ConvertExceptionToModel(
            Context(validationErrorStatus: 422),
            ThrownReading("{\"genre\":5}", "$.genre")
        );

        Assert.Equal(422, status);
        Assert.Equal(
            "body.genre",
            Assert.Single(Assert.IsType<RequestValidationError>(model).Errors).Field
        );
    }

    /// <summary>
    /// So does an omitted required member, which the deserializer refuses on the validator's behalf
    /// and this converter already answers in the validator's own shape.
    /// </summary>
    [VerifyTest]
    public void AMissingRequiredMemberAnswersTheDeclaredValidationStatus()
    {
        var (status, model) = Converter.ConvertExceptionToModel(
            Context(validationErrorStatus: 422),
            new JsonException(
                "JSON deserialization for type 'CreateEvent' was missing required properties: 'genre'."
            )
        );

        Assert.Equal(422, status);
        Assert.Equal(
            "required",
            Assert.Single(Assert.IsType<RequestValidationError>(model).Errors).Code
        );
    }

    /// <summary>
    /// Both routes to a refused body agree, which is the whole point: one operation, one validation
    /// status.
    /// </summary>
    [VerifyTest]
    public void AConstraintFailureAndAnUnreadableBodyAnswerTheSameStatus()
    {
        var context = Context(validationErrorStatus: 422);

        var (fromFilter, _) = Converter.ConvertExceptionToModel(
            context,
            new ValidationException(
                ValidationModules.ValidationResult.FromErrors(
                    new[]
                    {
                        new ValidationModules.ValidationError(
                            "body.name",
                            "required",
                            "name is required"
                        ),
                    }
                )
            )
        );

        var (fromDeserializer, _) = Converter.ConvertExceptionToModel(
            context,
            new JsonException("'cooking' is not a value Genre declares.")
        );

        Assert.Equal(fromFilter, fromDeserializer);
    }

    /// <summary>
    /// An operation that declared nothing still answers the stock 400, which is what every
    /// code-first handler does.
    /// </summary>
    [VerifyTest]
    public void AnUnreadableBodyStillAnswers400WhereNothingDeclaredAStatus()
    {
        var (status, _) = Converter.ConvertExceptionToModel(
            Context(),
            new JsonException("'cooking' is not a value Genre declares.")
        );

        Assert.Equal(400, status);
    }

    /// <summary>
    /// The declared status is for validation, not for everything the operation can fail at. A
    /// server fault on an operation declaring 422 is still a 500.
    /// </summary>
    [VerifyTest]
    public void TheDeclaredValidationStatusDoesNotMoveAnUnrelatedFailure()
    {
        var (status, _) = Converter.ConvertExceptionToModel(
            Context(validationErrorStatus: 422),
            new InvalidOperationException("disk on fire")
        );

        Assert.Equal(500, status);
    }

    #endregion

    #region Timeouts

    /// <summary>
    /// A context whose handler carries <paramref name="metadata"/>, which is where the converter
    /// reads a declared deadline's status from.
    /// </summary>
    private static IExecutionContext ContextFor(params object[] metadata)
    {
        var response = Substitute.For<IExecutionResponse>();
        response.Headers.Returns(new Dictionary<string, StringValues>());

        var context = Substitute.For<IExecutionContext>();
        context.Response.Returns(response);
        context.HandlerInfo.Returns(
            new ExecutionRequestHandlerInfo(
                "/rates",
                "GET",
                typeof(ExceptionToModelConverterTests),
                "Read",
                metadata: metadata
            )
        );

        return context;
    }

    /// <summary>
    /// The status the timeout feature produces. It comes from here rather than from
    /// <c>TimeoutFilter</c> because serialization happens inside the filter's span - by the time
    /// the filter regains control the response is already written. Without this rule the whole
    /// feature answers 500 and is invisible.
    /// </summary>
    [VerifyTest]
    public void ACancelledRequestOnABoundedHandlerIs504()
    {
        var (status, model) = Converter.ConvertExceptionToModel(
            ContextFor(new TimeoutAttribute()),
            new OperationCanceledException()
        );

        Assert.Equal(504, status);
        Assert.Equal("urn:hardened:problem:gateway-timeout", Assert.IsType<ErrorModel>(model).Type);
    }

    /// <summary>
    /// A handler nothing bounds has no deadline to have missed, so whatever cancelled it is not
    /// this framework's timeout and is not described as one. ASP.NET Core draws the line in the
    /// same place: its <c>DefaultPolicy</c> is null until an application sets one, and its
    /// middleware answers only for endpoints a policy covers.
    /// </summary>
    [VerifyTest]
    public void ACancelledRequestOnAnUnboundedHandlerIsStillAServerFault()
    {
        var (status, model) = Converter.ConvertExceptionToModel(
            Context(),
            new OperationCanceledException()
        );

        Assert.Equal(500, status);
        Assert.Equal(
            "urn:hardened:problem:internal-server-error",
            Assert.IsType<ErrorModel>(model).Type
        );
    }

    /// <summary>
    /// What <c>Task.Delay</c> and every <c>HttpClient</c> call actually throw. A rule matching
    /// only <c>OperationCanceledException</c> by exact type would miss every real timeout.
    /// </summary>
    [VerifyTest]
    public void ATaskCancelledOnTheDeadlineIs504()
    {
        var (status, _) = Converter.ConvertExceptionToModel(
            ContextFor(new TimeoutAttribute()),
            new TaskCanceledException()
        );

        Assert.Equal(504, status);
    }

    /// <summary>
    /// A client that hangs up cancels the same linked token and arrives as the same exception, so
    /// it reads as 504 too. Nobody receives it either way, and 504 describes a disconnect less
    /// wrongly than 500 does.
    /// </summary>
    [VerifyTest]
    public void ADisconnectOnABoundedHandlerReadsTheSameAsADeadline()
    {
        using var disconnected = new CancellationTokenSource();
        disconnected.Cancel();

        var (status, _) = Converter.ConvertExceptionToModel(
            ContextFor(new TimeoutAttribute()),
            new OperationCanceledException(disconnected.Token)
        );

        Assert.Equal(504, status);
    }

    /// <summary>
    /// An operation shedding load rather than waiting on something says so, and only that spelling
    /// can: the application-wide default has no handler metadata to be read from and always
    /// answers 504.
    /// </summary>
    [VerifyTest]
    public void ADeclaredStatusIsWhatTheCallerSees()
    {
        var context = ContextFor(new TimeoutAttribute { Status = 503, RetryAfterSeconds = 30 });

        var (status, model) = Converter.ConvertExceptionToModel(
            context,
            new TaskCanceledException()
        );

        Assert.Equal(503, status);
        Assert.Equal(
            "urn:hardened:problem:service-unavailable",
            Assert.IsType<ErrorModel>(model).Type
        );
        Assert.Equal("30", context.Response.Headers[KnownHeaders.RetryAfter]);
    }

    /// <summary>
    /// A deadline out at a dependency knows nothing about when that dependency recovers, so the
    /// default sends no number.
    /// </summary>
    [VerifyTest]
    public void A504SendsNoRetryAfter()
    {
        var context = ContextFor(new TimeoutAttribute());

        Converter.ConvertExceptionToModel(context, new TaskCanceledException());

        Assert.False(context.Response.Headers.ContainsKey(KnownHeaders.RetryAfter));
    }

    /// <summary>
    /// Nearest wins, and the metadata order is the precedence: an operation's own declaration is
    /// emitted ahead of its class's, so the method's status is the one a caller sees even where the
    /// class asked for something else.
    /// </summary>
    [VerifyTest]
    public void TheNearestDeclarationIsTheOneThatDecidesTheStatus()
    {
        var context = ContextFor(
            new TimeoutAttribute { Milliseconds = 2000 }, // the method
            new TimeoutAttribute { Milliseconds = 500, Status = 503 }
        ); // its class

        var (status, _) = Converter.ConvertExceptionToModel(context, new TaskCanceledException());

        Assert.Equal(504, status);
    }

    /// <summary>
    /// Nothing about the timeout reaches the caller beyond the fact of it, which is the same rule
    /// the anonymous 500 follows.
    /// </summary>
    [VerifyTest]
    public void TheTimeoutBodyCarriesNothingAboutTheRequest()
    {
        var (_, model) = Converter.ConvertExceptionToModel(
            ContextFor(new TimeoutAttribute()),
            new OperationCanceledException("upstream rates.example.com never answered")
        );

        Assert.DoesNotContain("rates.example.com", Assert.IsType<ErrorModel>(model).Detail);
    }

    #endregion

    // ---------------------------------------------------------------- every refusal, declared

    /// <summary>
    /// A context whose handler declares <paramref name="body"/> at <paramref name="status"/>, and
    /// carries <paramref name="metadata"/>.
    /// </summary>
    private static IExecutionContext Declaring(
        int status,
        object body,
        int? validationErrorStatus = null,
        params object[] metadata
    )
    {
        var response = Substitute.For<IExecutionResponse>();
        response.Headers.Returns(new Dictionary<string, StringValues>());

        var context = Substitute.For<IExecutionContext>();
        context.Response.Returns(response);
        context.HandlerInfo.Returns(
            new ExecutionRequestHandlerInfo(
                "/photos",
                "POST",
                typeof(ExceptionToModelConverterTests),
                "Upload",
                metadata: metadata,
                validationErrorStatus: validationErrorStatus,
                declaredErrorBodies: new Dictionary<int, object> { { status, body } }
            )
        );

        return context;
    }

    /// <summary>
    /// The 0.41 trial's A-05: a form over its limit answered <c>ErrorModel</c> where the operation
    /// declares 413 with the <c>ContentTooLarge</c> problem.
    /// </summary>
    [VerifyTest]
    public void AFormOverItsLimitAnswersTheDeclaredBody()
    {
        var declared = new { Title = "Content Too Large", Status = 413 };

        var (status, model) = Converter.ConvertExceptionToModel(
            Declaring(413, declared),
            new FormBodyTooLargeException(16_000_000)
        );

        Assert.Equal(413, status);
        Assert.Same(declared, model);
    }

    /// <summary>B-10: the timeout's 504 answered <c>ErrorModel</c> where a contract declares one.</summary>
    [VerifyTest]
    public void AMissedDeadlineAnswersTheDeclaredBody()
    {
        var declared = new { Title = "Gateway Timeout", Status = 504 };

        var (status, model) = Converter.ConvertExceptionToModel(
            Declaring(504, declared, metadata: new TimeoutAttribute()),
            new OperationCanceledException()
        );

        Assert.Equal(504, status);
        Assert.Same(declared, model);
    }

    /// <summary>
    /// B-14 and C-04: a contract declaring its own 400 published only that shape and was answered
    /// the framework's envelope. The declared body is what a generated client reads.
    /// </summary>
    [VerifyTest]
    public void AValidationFailureAnswersTheDeclaredBody()
    {
        var declared = new { Title = "Bad Request", Status = 400 };

        var (status, model) = Converter.ConvertExceptionToModel(
            Declaring(400, declared),
            new ValidationException(ValidationModules.ValidationResult.Valid)
        );

        Assert.Equal(400, status);
        Assert.Same(declared, model);
    }

    [VerifyTest]
    public void AValidationFailureAnswersTheBodyDeclaredAtTheValidationStatus()
    {
        var declared = new { Title = "Unprocessable Content", Status = 422 };

        var (status, model) = Converter.ConvertExceptionToModel(
            Declaring(422, declared, validationErrorStatus: 422),
            new ValidationException(ValidationModules.ValidationResult.Valid)
        );

        Assert.Equal(422, status);
        Assert.Same(declared, model);
    }

    [VerifyTest]
    public void AnUnreadableBodyAnswersTheDeclaredBody()
    {
        var declared = new { Title = "Bad Request", Status = 400 };

        var (status, model) = Converter.ConvertExceptionToModel(
            Declaring(400, declared),
            new JsonException("'h' is an invalid start of a value.")
        );

        Assert.Equal(400, status);
        Assert.Same(declared, model);
    }

    [VerifyTest]
    public void ABadRequestAnswersTheDeclaredBody()
    {
        var declared = new { Title = "Bad Request", Status = 400 };

        var (status, model) = Converter.ConvertExceptionToModel(
            Declaring(400, declared),
            new BadRequestException("The value of id is not an integer.")
        );

        Assert.Equal(400, status);
        Assert.Same(declared, model);
    }

    [VerifyTest]
    public void AnUnhandledFaultAnswersTheDeclaredBody()
    {
        var declared = new { Title = "Internal Server Error", Status = 500 };

        var (status, model) = Converter.ConvertExceptionToModel(
            Declaring(500, declared),
            new InvalidOperationException("connection string 'Password=hunter2' failed")
        );

        Assert.Equal(500, status);
        Assert.Same(declared, model);
    }

    /// <summary>
    /// The 406 carries a body of its own, naming what the operation produces. A body the operation
    /// declares for 406 still wins, as it does for every other refusal.
    /// </summary>
    [VerifyTest]
    public void ANotAcceptableAnswersTheDeclaredBodyOverItsOwn()
    {
        var declared = new { Title = "Not Acceptable", Status = 406 };

        var (status, model) = Converter.ConvertExceptionToModel(
            Declaring(406, declared),
            new Hardened.Requests.Abstract.Serializer.NotAcceptableException(["application/json"])
        );

        Assert.Equal(406, status);
        Assert.Same(declared, model);
    }

    [VerifyTest]
    public void ANotAcceptableWithNothingDeclaredNamesWhatIsProduced()
    {
        var (status, model) = Converter.ConvertExceptionToModel(
            Context(),
            new Hardened.Requests.Abstract.Serializer.NotAcceptableException(["application/json"])
        );

        Assert.Equal(406, status);
        Assert.Equal(
            "This operation produces application/json.",
            Assert.IsType<ErrorModel>(model).Detail
        );
    }
}
