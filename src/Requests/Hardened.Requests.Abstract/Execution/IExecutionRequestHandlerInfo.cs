using Hardened.Requests.Abstract.Authorization;
using Hardened.Requests.Abstract.Timeouts;

namespace Hardened.Requests.Abstract.Execution;

public interface IExecutionRequestHandlerInfo
{
    string Path { get; }

    string Method { get; }

    Type HandlerType { get; }

    string InvokeMethod { get; }

    /// <summary>
    /// The status a successful response carries, or null for 200.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Set from whichever front end declared it: a description's <c>responses:</c> key for a
    /// specification-first handler, <c>[Post(SuccessStatus = 201)]</c> for a hand-written one. Both
    /// arrive through <c>RequestHandlerModel.ResponseInformation.DefaultStatusCode</c>, so there is
    /// one runtime behaviour rather than two.
    /// </para>
    /// <para>
    /// This and the two below were dead until 2026-08-20 - declared here, never set, never read. The
    /// attributes that would have carried them were removed rather than wired in August, on the
    /// grounds that nothing read them; the reason nothing could was that a hand-written handler
    /// asserting a status has no source of truth behind it, and a described one does.
    /// </para>
    /// </remarks>
    int? SuccessStatus => null;

    int? FailureStatus => null;

    /// <summary>
    /// The status a null return carries, or null for the method-based default.
    /// </summary>
    /// <remarks>
    /// Null means 404 for GET and PUT, 200 for POST and DELETE - see
    /// <c>NullValueResponseHandler</c>. It is not derived from the description: null means the
    /// handler found nothing, which is 404, and reading it off whatever error an operation happens
    /// to declare would have the framework assert something the handler never said.
    /// </remarks>
    int? NullResponseStatus => null;

    /// <summary>
    /// What a null return writes as its body, or null to write nothing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A generated instance of the schema the description declared for that status, holding the
    /// status and its reason phrase and nothing else. Shaped as the contract says so a client
    /// generated from the same document can read it; generic in content so it reveals nothing about
    /// why the handler found nothing.
    /// </para>
    /// <para>
    /// A handler that wants to say more throws the declared exception type instead, which carries a
    /// body it wrote. That is the division: return null when there is nothing to say, throw when
    /// there is.
    /// </para>
    /// </remarks>
    object? NullResponseBody => null;

    /// <summary>
    /// The media types this operation can produce, in the server's preference order.
    /// </summary>
    /// <remarks>
    /// <para>
    /// From a described operation's <c>content:</c> keys or a hand-written
    /// <c>[SupportedContentTypes]</c>. The first entry is what <c>Accept: */*</c> - or a request
    /// carrying no <c>Accept</c> at all - is answered with, because the first representation a
    /// document lists is the one it leads with.
    /// </para>
    /// <para>
    /// Empty means the operation said nothing, and negotiation behaves exactly as it did before any
    /// of this: every registered serializer is asked, and <c>*/*</c> takes whichever answers first.
    /// That is not the same as an empty set, which would mean the operation produces nothing.
    /// </para>
    /// </remarks>
    IReadOnlyList<string> ProducedContentTypes => Array.Empty<string>();

    /// <summary>
    /// The media types this operation's failures are declared with, where a description declared
    /// them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A contract can declare a failure as <c>application/problem+json</c> beside a success declared
    /// as <c>application/json</c>. <see cref="ProducedContentTypes"/> carries both, because either
    /// may be answered, so a failure negotiated within it went out as the first one the client
    /// accepted: the success's media type, under the status the document declares otherwise. A
    /// response of 400 or above is negotiated within these instead.
    /// </para>
    /// <para>
    /// Empty means nothing declared them apart, and a failure negotiates within
    /// <see cref="ProducedContentTypes"/> as a success does.
    /// </para>
    /// </remarks>
    IReadOnlyList<string> ErrorContentTypes => Array.Empty<string>();

    /// <summary>
    /// The media types this operation's successes are declared with, where a description declared
    /// them apart from its failures.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What a 406 names. It said "This operation produces application/json,
    /// application/problem+json." when <see cref="ProducedContentTypes"/> carried a failure's media
    /// type beside the success's, and a client cannot ask for a success as a problem document.
    /// </para>
    /// <para>
    /// Empty means nothing declared them apart, and the 406 names
    /// <see cref="ProducedContentTypes"/>.
    /// </para>
    /// </remarks>
    IReadOnlyList<string> SuccessContentTypes => Array.Empty<string>();

    /// <summary>
    /// The identifier of the parameter bound from the request body, or null when the handler
    /// takes none.
    /// </summary>
    /// <remarks>
    /// Carried so a failure inside deserialization can name its fields with the same prefix the
    /// generated validators use. The converter hardcoded <c>body</c>, which is right only where
    /// the parameter happens to be called that - so the filter and the deserializer disagreed
    /// about the same member's path on any handler that named it something else.
    /// </remarks>
    string? BodyParameterName => null;

    /// <summary>
    /// The status a validation failure answers with, or null for the stock 400.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Set from a described operation declaring 422, and from a hand-written handler carrying
    /// <c>[Throws&lt;RequestValidationError&gt;(422)]</c>. A contract that publishes a 422 for its
    /// validation error is a promise the converter has to keep, and that attribute is how a
    /// code-first handler publishes the same one - so the status is derived from the declaration
    /// the document already reads rather than asserted a second time on a verb attribute, which is
    /// what those attributes dropped it for.
    /// </para>
    /// <para>
    /// Every refusal that answers the validation envelope, not only the ones a generated filter
    /// raises: an undeclared enum value and malformed JSON are caught inside deserialization and
    /// answer this too. Which layer caught the value is not visible to the caller, so it cannot
    /// decide the status.
    /// </para>
    /// </remarks>
    int? ValidationErrorStatus => null;

    /// <summary>
    /// The body the operation declares for a status, for the refusals the pipeline raises itself.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A generated instance of the schema the description declared for that status, holding the
    /// status and its reason phrase and nothing else - the same instances
    /// <see cref="NullResponseBody"/> is taken from, and shared with it.
    /// </para>
    /// <para>
    /// Read only where the exception carries no body of its own. A handler that throws the
    /// generated exception type has written one, and that one wins; a refusal the framework raises
    /// has none, because <c>AuthorizationException</c> and its siblings cannot know the shape a
    /// document declared. Without this a contract-first application published a <c>Problem</c> for
    /// its 401 and answered <c>{"type":"AuthorizationException",…}</c> - an undescribed shape at a
    /// described status, which a generated client has no branch for.
    /// </para>
    /// <para>
    /// Empty means the description declared no body for any status it names, which leaves every
    /// refusal answering the generic <c>ErrorModel</c> exactly as it did.
    /// </para>
    /// </remarks>
    IReadOnlyDictionary<int, object> DeclaredErrorBodies => NoDeclaredErrorBodies;

    /// <summary>
    /// What <see cref="DeclaredErrorBodies"/> answers where nothing was declared.
    /// </summary>
    /// <remarks>
    /// A field rather than a fresh instance, because a default member is evaluated on every read
    /// and this one is read on every refusal. <c>Array.Empty</c> is what the members above use;
    /// there is no dictionary equivalent to reach for.
    /// </remarks>
    private static readonly IReadOnlyDictionary<int, object> NoDeclaredErrorBodies =
        new Dictionary<int, object>();

    /// <summary>
    /// How the framework's record for a status, thrown, becomes the body the operation declares for
    /// that status.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One entry per status whose declared body can be built from the record, which is the rule a
    /// response set's conversion from a returned <c>NotFound</c> follows. The function takes the
    /// thrown value and answers the declared body, or null where the value is not the record for
    /// that status. So <c>throw new NotFound("todo", "...").AsException()</c> sends the contract's
    /// <c>TodoNotFound</c> rather than a problem document the contract never declared.
    /// </para>
    /// <para>
    /// The entry at <see cref="ValidationErrorStatus"/>, or at 400 where that is null, also takes
    /// the framework's <c>RequestValidationError</c>, where the declared body has a member to carry
    /// its field errors: an <c>errors</c> array or map, a <c>detail</c>, or a Smithy error's
    /// <c>message</c>.
    /// </para>
    /// <para>
    /// Empty where the operation declares no such body, which leaves a thrown record answering
    /// itself exactly as it did.
    /// </para>
    /// </remarks>
    IReadOnlyDictionary<int, Func<object, object?>> DeclaredErrorConversions =>
        NoDeclaredErrorConversions;

    /// <summary>
    /// What <see cref="DeclaredErrorConversions"/> answers where nothing was declared.
    /// </summary>
    private static readonly IReadOnlyDictionary<
        int,
        Func<object, object?>
    > NoDeclaredErrorConversions = new Dictionary<int, Func<object, object?>>();

    /// <summary>
    /// The request headers the operation reads, by their wire names: the parameters it binds from a
    /// header and the headers its filters declare with <c>[ReadsHeader]</c>.
    /// </summary>
    /// <remarks>
    /// What a CORS preflight allows beside the configured headers. A contract that requires a header
    /// on every operation was otherwise unreachable from a browser until someone listed the same
    /// header again in the CORS configuration.
    /// </remarks>
    IReadOnlyList<string> RequestHeaders => Array.Empty<string>();

    /// <summary>
    /// The query keys the operation binds, by their wire names: its query parameters and the
    /// members of a model it binds from the query string.
    /// </summary>
    /// <remarks>
    /// What <c>VaryByQuery</c> with no keys varies a cached response on, so the key follows the
    /// contract instead of a list restated by hand.
    /// </remarks>
    IReadOnlyList<string> QueryParameters => Array.Empty<string>();

    IReadOnlyList<IExecutionRequestParameter> Parameters { get; }

    IReadOnlyList<object> Metadata => Array.Empty<object>();

    /// <summary>
    /// Whether the handler answers with a stream - an <c>IAsyncEnumerable&lt;T&gt;</c> written
    /// item by item - rather than a value serialized once.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Set by the generator from the return type, which is the only place the answer is known: at
    /// run time the choice between the buffered and the streaming IO filter has already been
    /// made, and nothing downstream can read it back. A filter that would buffer the response -
    /// the conditional-GET stage holding a body back to hash it - reads this to stand down, because
    /// holding a stream back is the one thing a stream exists not to have done to it.
    /// </para>
    /// <para>
    /// A default rather than an abstract member, so an implementation compiled before it existed
    /// keeps loading and reads as buffered, which is what every handler was before streaming had a
    /// flag.
    /// </para>
    /// </remarks>
    bool StreamsResponse => false;

    /// <summary>
    /// Whether the handler returns <c>byte[]</c> or <c>Stream</c>, so nothing serializes its
    /// response.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Returning either is the handler saying it controls its own serialization: the bytes go out
    /// unchanged under the content type the operation declares. The pass-through writer is bound as
    /// the handler's pipeline is composed and no serializer is consulted on any request.
    /// </para>
    /// <para>
    /// Set by the generator from the return type, which is the only place the answer is known, and
    /// the reason a declaration is required on these handlers: there is no default content type for
    /// bytes that anyone could guess at. A <c>string</c> is deliberately not one of them - it has a
    /// JSON reading, which is what a handler declaring nothing answers with.
    /// </para>
    /// <para>
    /// A default rather than an abstract member, so an implementation compiled before it existed
    /// keeps loading and reads as serialized, which is what every handler was before the return
    /// type decided.
    /// </para>
    /// </remarks>
    bool WritesRawBytes => false;

    /// <summary>
    /// What this handler requires of its caller, or null if nothing does.
    /// </summary>
    /// <remarks>
    /// <para>
    /// First-class data rather than something the authorization filter re-derives from
    /// <see cref="Metadata"/> on its own. Attributes are one source of it; a convention applied
    /// while this info was built is another, and a handler registered by hand can state one without
    /// inventing an attribute to carry it. One requirement, whatever contributed to it.
    /// </para>
    /// <para>
    /// <b>One rather than a list, because everything conjoins.</b> Contributions are combined with
    /// <see cref="Requirement.AllOf"/>, which flattens, so ten sources produce one node of ten
    /// rather than a chain - and a list would carry nothing the combined tree does not. A
    /// contribution can therefore only narrow what is admitted. Alternatives live inside a single
    /// requirement, never between two of them.
    /// </para>
    /// <para>
    /// Grants do not appear here. This is the whole authorization answer for the handler, expressed
    /// the one way the runtime evaluates it, and the grants it names are reachable through
    /// <see cref="Requirement.RequiredGrants"/> when a refusal has to say what it wanted.
    /// </para>
    /// <para>
    /// The default derives from <see cref="Metadata"/>, so an implementation that carries attributes
    /// and nothing else is already correct. <c>ExecutionRequestHandlerInfo</c> computes it once
    /// instead, since it is asked for every handler as its filter chain is built.
    /// </para>
    /// </remarks>
    Requirement? Requirement => RequirementFrom(Metadata);

    /// <summary>
    /// Conjoins the requirement of every authorization attribute in <paramref name="metadata"/>.
    /// </summary>
    /// <remarks>
    /// Shared with implementations that precompute, so both spellings mean the same thing rather
    /// than agreeing by inspection.
    /// </remarks>
    static Requirement? RequirementFrom(IReadOnlyList<object> metadata)
    {
        List<Requirement>? requirements = null;

        foreach (var item in metadata)
        {
            if (item is IAuthorizeAttribute authorize)
            {
                (requirements ??= []).Add(authorize.Requirement);
            }
        }

        return requirements == null ? null : Authorization.Requirement.AllOf([.. requirements]);
    }

    /// <summary>
    /// How long this handler may take and what its caller is told when it does not finish, or null
    /// if nothing bounds it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// First-class data for the same reason <see cref="Requirement"/> is. An attribute on the
    /// operation is one source of it; the class, the handler's assembly, the entry point's default
    /// and an <c>IRequestTimeoutConvention</c> are others, and a handler registered by hand can
    /// state one without inventing an attribute to carry it. One budget, whatever contributed to
    /// it - so the filter that enforces it and the converter that turns its expiry into a status
    /// read the same answer rather than each re-deriving one from <see cref="Metadata"/>.
    /// </para>
    /// <para>
    /// <b>Most specific wins, and nothing is combined.</b> Unlike a requirement, two budgets do not
    /// compose into a third: the operation's beats its class's, which beats its assembly's, which
    /// beats the entry point's. A convention is the exception and folds in with
    /// <c>TimeoutPolicy.Tighter</c>, because it can only tighten.
    /// </para>
    /// <para>
    /// The default reads the operation and its class out of <see cref="Metadata"/>, so an
    /// implementation that carries attributes and nothing else is already correct for the two rungs
    /// a handler can answer alone. <c>ExecutionRequestHandlerInfo</c> computes it once instead, and
    /// <c>ExecutionHelper</c> amends the fully resolved value on as the chain is built.
    /// </para>
    /// </remarks>
    TimeoutPolicy? Timeout => TimeoutFrom(Metadata);

    /// <summary>
    /// The first deadline declared in <paramref name="metadata"/>, or null.
    /// </summary>
    /// <remarks>
    /// <para>
    /// First rather than tightest, because the order is the precedence. The generator emits an
    /// operation's own attributes ahead of its class's, so first-match is
    /// operation-beats-class - which is what lets a method loosen what its controller declared,
    /// something a tightest-wins rule could not express.
    /// </para>
    /// <para>
    /// That ordering is therefore load-bearing rather than incidental.
    /// <c>HandlerMetadataOrderTests</c> pins it.
    /// </para>
    /// <para>
    /// Shared with implementations that precompute, so both spellings mean the same thing rather
    /// than agreeing by inspection.
    /// </para>
    /// </remarks>
    static TimeoutPolicy? TimeoutFrom(IReadOnlyList<object> metadata)
    {
        foreach (var item in metadata)
        {
            if (item is IDeclaresTimeout declares)
            {
                return declares.Timeout;
            }
        }

        return null;
    }
}
