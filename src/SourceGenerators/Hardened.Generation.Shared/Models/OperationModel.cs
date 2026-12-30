namespace Hardened.Generation.Models;

internal class OperationModel : IEquatable<OperationModel>
{
    public string OperationId { get; set; } = "";

    /// <summary>
    /// The C# name this operation's method, handler and parameter interface are built from.
    /// </summary>
    /// <remarks>
    /// Separate from <see cref="OperationId"/>, which is the document's own and stays as written -
    /// it is what a reader matches against and what the code-first direction round-trips. Cloudflare
    /// declares both <c>DeleteWebhook</c> and <c>deleteWebhook</c>, so the two ids are distinct and
    /// the two C# names have to be made so.
    /// </remarks>
    public string MethodName
    {
        get =>
            _methodName.Length > 0
                ? _methodName
                : Generation.NamingHelper.ToPascalCase(OperationId);
        set => _methodName = value ?? "";
    }

    private string _methodName = "";

    /// <summary>
    /// The C# name of the container this operation's declared responses are returned in.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Allocated by <c>NameAllocator</c> against the same scope the schemas take their names from,
    /// because the container lands in the models namespace beside them and
    /// <c>{Operation}Response</c> is one of the commonest schema names in OpenAPI. A contract with
    /// an operation <c>sync</c> and a schema <c>SyncResponse</c> emitted the name twice into one
    /// namespace: CS0101 for the type, and a CS0556 behind it, because the container's implicit
    /// conversion from the schema became a conversion from itself.
    /// </para>
    /// <para>
    /// Falls back to the derived form, so a model built by hand - which every emitter test does -
    /// gets the name it always had without going through the allocator.
    /// </para>
    /// </remarks>
    public string ResponseContainerName
    {
        get => _responseContainerName.Length > 0 ? _responseContainerName : MethodName + "Response";
        set => _responseContainerName = value ?? "";
    }

    private string _responseContainerName = "";
    public string Path { get; set; } = "";
    public string HttpMethod { get; set; } = "";

    /// <summary>
    /// The exact token this operation is dispatched on, or null to route by path and method.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An RPC protocol wearing HTTP as an envelope does not route: every operation is one method on
    /// one path, and which operation it is comes from somewhere else. awsJson1_0 is POST / with an
    /// <c>X-Amz-Target</c> header naming <c>Service.Operation</c>, and the header value is this.
    /// </para>
    /// <para>
    /// It is deliberately not a protocol enum. What the routing table needs to know is whether an
    /// operation is selected by an exact token and what that token is - not which specification
    /// invented the idea. <see cref="Path"/> and <see cref="HttpMethod"/> keep their values either
    /// way, because a request still has to arrive at POST / for anything to dispatch at all.
    /// </para>
    /// </remarks>
    public string? DispatchKey { get; set; }

    /// <summary>
    /// The tag an operation is generated under, which is the first one it declares.
    /// </summary>
    /// <remarks>
    /// One, because this is a grouping key: it decides which service interface the operation lands
    /// on, and an operation has to land on exactly one. <see cref="Tags"/> carries the rest.
    /// </remarks>
    public string? Tag { get; set; }

    /// <summary>Every tag the operation declares, in declared order.</summary>
    /// <remarks>
    /// Separate from <see cref="Tag"/> rather than replacing it, because the two answer different
    /// questions and only one of them can be a single value. Generation needs one tag and this list
    /// would not tell it which; a description declares all of them, and dropping the rest silently
    /// reorganises the reference page a caller reads.
    /// </remarks>
    public List<string> Tags { get; set; } = new();

    /// <summary>The spec's <c>deprecated</c>, which becomes <c>[Obsolete]</c>.</summary>
    public bool IsDeprecated { get; set; }

    /// <summary>The operation's <c>summary</c>: the one-line form.</summary>
    /// <remarks>
    /// <para>
    /// Split from <see cref="Description"/> rather than folded into it. This field held
    /// <c>FirstNonEmpty(summary, description)</c>, which was right while the only consumer was the
    /// doc comment on a generated method - that wants one line, and the summary is the one-line
    /// form. It is wrong as soon as the model is also what a document is rendered from: a summary
    /// and a description are two fields in OpenAPI, and keeping the first while discarding the
    /// second published an operation whose long-form prose had silently disappeared.
    /// </para>
    /// <para>
    /// The preference did not go away, it moved to where it belongs -
    /// <c>ServiceInterfaceEmitter</c> reads summary first and falls back to description, so the
    /// generated code is unchanged and the model stops deciding for a reader it does not have.
    /// </para>
    /// </remarks>
    public string? Summary { get; set; }

    /// <summary>The operation's <c>description</c>: the long form, carried whole.</summary>
    public string? Description { get; set; }
    public List<ParameterModel> Parameters { get; set; } = new();
    public string? RequestBodyContentType { get; set; }
    public string? RequestBodyRef { get; set; }
    public string? RequestBodyType { get; set; }

    /// <summary>
    /// The request body's <c>format</c>, where it is a scalar the contract typed rather than named.
    /// </summary>
    /// <remarks>
    /// The mirror of <see cref="ResponseFormat"/>, and absent until it was needed: the response
    /// side carried the format and the request side dropped it, so a Smithy <c>blob</c> bound as
    /// <c>@httpPayload</c> came out <c>byte[]</c> on the way back and <c>string</c> on the way in.
    /// A parameter typed <c>string</c> cannot take a binary body, which is what made the operation
    /// one no client could call.
    /// </remarks>
    public string? RequestBodyFormat { get; set; }

    /// <summary>
    /// The media type the response schema was read from - "application/json", "text/plain",
    /// "text/html". Null when the operation declares no response content.
    /// </summary>
    public string? ResponseContentType { get; set; }

    /// <summary>
    /// The schema of one item of a streamed response, from OpenAPI 3.2's <c>itemSchema</c>.
    /// </summary>
    /// <remarks>
    /// Set instead of <see cref="ResponseRef"/> rather than beside it, because the two say
    /// different things: <c>schema</c> describes the whole body, <c>itemSchema</c> describes one of
    /// many. A generator reading both would have to guess which the response actually is.
    /// </remarks>
    public string? ItemSchemaRef { get; set; }

    /// <summary>Every <c>itemSchema</c> the operation declares that generates no stream.</summary>
    public List<UnstreamedItemModel> UnstreamedItems { get; set; } = new();

    public string? ResponseRef { get; set; }
    public string? ResponseType { get; set; }
    public string? ResponseFormat { get; set; }
    public bool ResponseIsArray { get; set; }
    public string? ResponseArrayItemsRef { get; set; }

    /// <summary>
    /// The array's element type, where the elements are primitives rather than a <c>$ref</c>.
    /// </summary>
    /// <remarks>
    /// Only the <c>$ref</c> was carried, so <c>items: {type: string}</c> left the mapper with
    /// nothing to name and every array-of-primitives response became <c>JsonElement</c>.
    /// Array-of-<c>$ref</c> worked, which is why it went unnoticed.
    /// </remarks>
    public string? ResponseArrayItemsType { get; set; }

    /// <summary>The element's <c>format</c>, which distinguishes int32 from int64 and date from date-time.</summary>
    public string? ResponseArrayItemsFormat { get; set; }
    public int SuccessStatusCode { get; set; } = 200;

    /// <summary>
    /// Every 2xx the specification declares, in status order.
    /// </summary>
    /// <remarks>
    /// The flat fields above still name the primary success - the lowest declared 2xx - and every
    /// consumer that reads them individually keeps working. This is the whole set, for the one
    /// consumer that needs it: an operation declaring more than one success has to state them in
    /// its return type, because the throw path that carries its other statuses cannot carry a
    /// success.
    ///
    /// It used to be collapsed. The parser looped over each 2xx assigning SuccessStatusCode and the
    /// flat fields on every pass, so 200 alongside 202 generated the 202 and discarded the other -
    /// silently, in a loop that already had both in hand.
    /// </remarks>
    public List<SuccessResponseModel> SuccessResponses { get; set; } = new();

    /// <summary>
    /// The non-2xx responses the specification declares, in status order.
    /// </summary>
    /// <remarks>
    /// The successes are in <see cref="SuccessResponses"/>, and the primary one also keeps the flat
    /// fields above, which every existing consumer reads individually.
    ///
    /// This used to say the success case was one response by construction. It was not - the parser
    /// collapsed the set by overwriting, which is a different thing and was never anybody's
    /// decision.
    /// </remarks>
    public List<ErrorResponseModel> ErrorResponses { get; set; } = new();

    /// <summary>
    /// Every media type the success response declares, in document order.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Distinct from <see cref="ResponseContentType"/>, which is the one media type the schema was
    /// read from - JSON where the operation offers it. That one decides the C# return type; this one
    /// is the set the response is negotiated against, and an operation offering both JSON and
    /// plain text has one of the first and two of the second.
    /// </para>
    /// <para>
    /// Document order matters: it is what an <c>Accept</c> of <c>*/*</c> resolves to, because the
    /// first representation a document lists is the one it leads with.
    /// </para>
    /// </remarks>
    public List<string> ProducedContentTypes { get; set; } = new();

    /// <summary>
    /// The media types the <em>success</em> responses declare, in document order.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The first half of <see cref="ProducedContentTypes"/>, kept apart because the two answer
    /// different questions. That list is what the response is negotiated against and has to carry
    /// the error representations too, or an operation answering <c>text/plain</c> declares a set no
    /// error model can travel as and every refusal on it reaches the caller as an empty 500.
    /// </para>
    /// <para>
    /// This one is what the document says the success <em>is</em>. Describing it with the union
    /// published <c>application/json</c> on a <c>text/plain</c> success, which is true of the wire
    /// and untrue of the contract: the JSON there is the refusal's, and a client generator reading
    /// it typed the success as two things.
    /// </para>
    /// </remarks>
    public List<string> SuccessContentTypes { get; set; } = new();

    /// <summary>
    /// The media types the <em>error</em> responses declare, in document order.
    /// </summary>
    /// <remarks>
    /// The other half. An error body goes out as one of these, and the document says so rather than
    /// naming <c>application/json</c> for every operation.
    /// </remarks>
    public List<string> ErrorContentTypes { get; set; } = new();

    /// <summary>
    /// Opt in to a <c>byte[]</c> signature for a response the spec types as a string.
    /// </summary>
    /// <remarks>
    /// The default stays <c>string</c>, which is what <c>type: string</c> means and what a caller
    /// reading the document expects. <c>byte[]</c> is a performance choice about a payload the
    /// application already holds encoded: RawOutputHelper writes a byte[] straight to the body,
    /// where a string is UTF-8 encoded into a fresh array on every request. It only pays when the
    /// value is cached - encoding per request just moves the allocation - so it is the author's
    /// call rather than something inferred from the schema.
    /// </remarks>
    public bool RawBytesResponse { get; set; }

    /// <summary>
    /// How long this operation may take, or null where the description declares no deadline.
    /// </summary>
    /// <remarks>
    /// Reaches the handler as a <c>TimeoutAttribute</c> in its metadata rather than as a filter,
    /// because that is the rung the runtime's cascade reads: a budget in a model and one on a
    /// method then resolve against each other by the same nearest-wins rule instead of both
    /// installing a deadline.
    /// </remarks>
    public TimeoutModel? Timeout { get; set; }

    /// <summary>
    /// Whether this operation's validation stops at its first failure, as the <c>ValidationStopMode</c>
    /// member the description names, or null where it declares nothing.
    /// </summary>
    /// <remarks>
    /// Reaches the handler as a <c>ValidationModeAttribute</c> in its metadata, the way
    /// <see cref="Timeout"/> reaches it as a <c>TimeoutAttribute</c>, so a mode in a model and one on
    /// the implementation resolve against each other by the runtime's nearest-wins rule.
    /// </remarks>
    public string? ValidationMode { get; set; }

    /// <summary>
    /// The interfaces this operation's generated <c>Parameters</c> type implements, as the
    /// fully qualified names <c>x-hardened-request-interfaces</c> gives.
    /// </summary>
    /// <remarks>
    /// The list in effect for the operation: the document's, then the path item's, then the
    /// operation's, each name once. An empty list at a level clears what that level inherits, so
    /// this holds the result and not the three declarations.
    /// </remarks>
    public List<string> RequestInterfaces { get; set; } = new();

    // x-filters: typed filter attribute instances applied to this operation
    public List<FilterInstanceModel> FilterInstances { get; set; } = new();

    /// <summary>
    /// The alternatives a caller may satisfy this operation's declared authorization by, as an OR of
    /// ANDs. Empty where the description declares none, or declares only what this cannot model.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only <c>oauth2</c> and <c>openIdConnect</c> carry scopes, and a scope name is read as a grant
    /// name. Every other scheme type is required by the specification to declare an empty array, so
    /// it says "be authenticated" and nothing more.
    /// </para>
    /// <para>
    /// <b>Empty is not the same as public.</b> An operation declaring <c>security: []</c> - the
    /// specification's way of opting out of a document-level default - lands here as empty, and so
    /// does one that declares nothing at all. Neither produces a requirement, and neither may
    /// <em>remove</em> one: a requirement derived from a description is conjoined with whatever the
    /// handler declared, exactly as a convention's is, so a description cannot open a route the code
    /// protected. <c>[AllowAnonymous]</c> stays the only thing that can.
    /// </para>
    /// </remarks>
    public List<AuthorizationBranchModel> AuthorizationBranches { get; set; } = new();

    /// <summary>
    /// The operation's declared security, each entry one OpenAPI requirement object as JSON.
    /// </summary>
    /// <remarks>
    /// For the published document only - enforcement reads
    /// <see cref="AuthorizationBranches"/>. Kept separately because the two answer different
    /// questions: a branch is what the filter checks, a requirement is what the contract said,
    /// scopes and all, and the document must repeat the contract.
    /// </remarks>
    public List<string> SecurityRequirements { get; set; } = new();

    // Validation: body schema properties for validation filter generation
    public List<PropertyModel> RequestBodyProperties { get; set; } = new();
    public List<string> RequestBodyRequired { get; set; } = new();

    public bool HasValidationConstraints
    {
        get
        {
            foreach (var p in Parameters)
            {
                if (p.HasValidationConstraints)
                    return true;
            }
            foreach (var p in RequestBodyProperties)
            {
                if (p.HasValidationConstraints)
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Compares every field the generator reads.
    /// </summary>
    /// <remarks>
    /// This model is an incremental-pipeline cache key: Roslyn compares a freshly parsed value
    /// against the cached one to decide whether the downstream emit runs. Until this covered the
    /// response and request-body fields it compared only the operation's identity and its
    /// parameters, so editing a response schema, its media type or its status code produced a model
    /// that compared equal to the previous one and the generator served the code it had already
    /// emitted. The spec said one thing and the build kept shipping another.
    /// </remarks>
    public bool Equals(OperationModel? other)
    {
        if (other is null)
            return false;
        if (ReferenceEquals(this, other))
            return true;
        return OperationId == other.OperationId
            && Path == other.Path
            && ResponseContainerName == other.ResponseContainerName
            && HttpMethod == other.HttpMethod
            && DispatchKey == other.DispatchKey
            && Tag == other.Tag
            && Tags.SequenceEqual(other.Tags)
            && Summary == other.Summary
            && Description == other.Description
            && IsDeprecated == other.IsDeprecated
            && SuccessStatusCode == other.SuccessStatusCode
            && RequestBodyContentType == other.RequestBodyContentType
            && RequestBodyRef == other.RequestBodyRef
            && RequestBodyType == other.RequestBodyType
            && RequestBodyFormat == other.RequestBodyFormat
            && ResponseContentType == other.ResponseContentType
            && ItemSchemaRef == other.ItemSchemaRef
            && UnstreamedItems.SequenceEqual(other.UnstreamedItems)
            && RawBytesResponse == other.RawBytesResponse
            && ResponseRef == other.ResponseRef
            && ResponseType == other.ResponseType
            && ResponseFormat == other.ResponseFormat
            && ResponseIsArray == other.ResponseIsArray
            && ResponseArrayItemsRef == other.ResponseArrayItemsRef
            && ResponseArrayItemsType == other.ResponseArrayItemsType
            && ResponseArrayItemsFormat == other.ResponseArrayItemsFormat
            && SuccessResponses.SequenceEqual(other.SuccessResponses)
            && ErrorResponses.SequenceEqual(other.ErrorResponses)
            && ProducedContentTypes.SequenceEqual(other.ProducedContentTypes)
            && SuccessContentTypes.SequenceEqual(other.SuccessContentTypes)
            && ErrorContentTypes.SequenceEqual(other.ErrorContentTypes)
            && Parameters.SequenceEqual(other.Parameters)
            && FilterInstances.SequenceEqual(other.FilterInstances)
            && AuthorizationBranches.SequenceEqual(other.AuthorizationBranches)
            && SecurityRequirements.SequenceEqual(other.SecurityRequirements)
            && RequestBodyProperties.SequenceEqual(other.RequestBodyProperties)
            && RequestBodyRequired.SequenceEqual(other.RequestBodyRequired)
            && Equals(Timeout, other.Timeout)
            && ValidationMode == other.ValidationMode
            && RequestInterfaces.SequenceEqual(other.RequestInterfaces);
    }

    public override bool Equals(object? obj) => Equals(obj as OperationModel);

    /// <summary>
    /// Deliberately narrower than <see cref="Equals(OperationModel?)"/> - identity only, over three
    /// fields that never change for a given operation. Roslyn buckets by hash and then compares, so
    /// a hash must agree with equality but need not distinguish everything equality does.
    /// </summary>
    public override int GetHashCode()
    {
        unchecked
        {
            var hash = OperationId.GetHashCode();
            hash = (hash * 397) ^ Path.GetHashCode();
            hash = (hash * 397) ^ HttpMethod.GetHashCode();
            return hash;
        }
    }
}
