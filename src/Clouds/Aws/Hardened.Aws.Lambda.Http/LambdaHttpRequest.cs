using Amazon.Lambda.APIGatewayEvents;
using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Abstract.Headers;
using Hardened.Requests.Abstract.PathTokens;
using Hardened.Requests.Abstract.QueryString;
using Hardened.Requests.Runtime.Headers;
using Hardened.Requests.Runtime.Paths;
using Hardened.Requests.Runtime.QueryString;
using Microsoft.Extensions.Primitives;

namespace Hardened.Aws.Lambda.Http;

/// <summary>
/// The web-shaped request, from a payload format 2.0 event.
/// </summary>
/// <remarks>
/// A function URL delivers the same shape, so both front doors bind this. Payload format 1.0 is a
/// different shape and binds <see cref="LambdaProxyRequest"/>; it is not this class with a branch
/// in it, which is what the design means by a payload format being a value rather than a fork.
/// </remarks>
public class LambdaHttpRequest : IExecutionRequest
{
    private readonly APIGatewayHttpApiV2ProxyRequest _proxyRequest;
    private readonly string _method;
    private IQueryStringCollection? _queryStringCollection;
    private IHeaderCollection? _headerCollection;
    private IReadOnlyList<string>? _cookies;
    private ITransportInfo? _transport;

    public LambdaHttpRequest(APIGatewayHttpApiV2ProxyRequest request, Stream body)
        : this(request, body, null, null, null, null, null, null) { }

    private LambdaHttpRequest(
        APIGatewayHttpApiV2ProxyRequest request,
        Stream body,
        string? method,
        string? path,
        IHeaderCollection? headers,
        IQueryStringCollection? queryString,
        IReadOnlyList<string>? cookies,
        ITransportInfo? transport
    )
    {
        _proxyRequest = request;
        _transport = transport;
        _method = method ?? request.RequestContext.Http.Method;
        Path = path ?? RoutedPath(request);
        _headerCollection = headers;
        _queryStringCollection = queryString;
        _cookies = cookies;
        Body = body;
    }

    /// <summary>
    /// <c>rawPath</c> without its stage, decoded by <see cref="PathDecoder"/> when the event came
    /// from a function URL.
    /// </summary>
    /// <remarks>
    /// <para>
    /// AWS documents neither front door's <c>rawPath</c>. What follows was measured by third
    /// parties, in the captures attached to hotsock/voker pull request 8 (September 2026), and is
    /// not a contract:
    /// </para>
    /// <list type="bullet">
    /// <item>A function URL sends the path exactly as the client wrote it.</item>
    /// <item>
    /// An HTTP API sends it already decoded. <c>%2F</c> and <c>%252F</c> both arrive as <c>/</c>,
    /// <c>//</c> collapses, and no field carries what the client sent.
    /// </item>
    /// </list>
    /// <para>
    /// So a function URL's path is decoded here, and means what a path on Kestrel means. An HTTP
    /// API's is left as it arrives, because decoding it again would turn the <c>%41</c> a client
    /// sent as <c>%252541</c> into <c>A</c>. The stage is removed before decoding, as
    /// <see cref="StripStagePath"/> describes, and a function URL has no stage to remove.
    /// </para>
    /// </remarks>
    private static string RoutedPath(APIGatewayHttpApiV2ProxyRequest request)
    {
        var path = StripStagePath(
            request.RawPath,
            request.RequestContext?.Stage,
            request.RequestContext?.DomainName
        );

        return IsFunctionUrl(request.RequestContext?.DomainName) ? PathDecoder.Decode(path) : path;
    }

    /// <summary>
    /// Whether <paramref name="domainName"/> is a function URL's host,
    /// <c>&lt;url-id&gt;.lambda-url.&lt;region&gt;.on.aws</c>.
    /// </summary>
    /// <remarks>
    /// Both front doors send payload format 2.0, and the host is the one field that tells them
    /// apart. It holds behind CloudFront too, because CloudFront addresses a function URL by this
    /// host. An HTTP API's host is <c>execute-api</c> or a custom domain.
    /// </remarks>
    internal static bool IsFunctionUrl(string? domainName)
    {
        const string Suffix = ".on.aws";
        const string Service = ".lambda-url";

        if (domainName == null || !domainName.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var host = domainName.AsSpan(0, domainName.Length - Suffix.Length);
        var region = host.LastIndexOf('.');

        if (region < 0 || region == host.Length - 1)
        {
            return false;
        }

        var service = host.Slice(0, region);

        return service.Length > Service.Length
            && service.EndsWith(Service, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// <paramref name="rawPath"/> without the named stage an HTTP API puts in front of it, so a
    /// route matches the same template whatever stage it is deployed to.
    /// </summary>
    /// <param name="rawPath">The path the event carries.</param>
    /// <param name="stage"><c>requestContext.stage</c>.</param>
    /// <param name="domainName"><c>requestContext.domainName</c>.</param>
    /// <remarks>
    /// <para>
    /// Removed only when the request came through the API's own <c>execute-api</c> host. A custom
    /// domain's API mapping sends the path without the stage, so there a first segment named like
    /// the stage is the client's, and <c>/orders/nope</c> under the stage <c>orders</c> routes as
    /// sent.
    /// </para>
    /// <para>
    /// Removed only as a whole segment. The stage <c>todo</c> is not a prefix of <c>/todos/1</c>,
    /// which a text comparison once routed as <c>s/1</c>.
    /// </para>
    /// </remarks>
    internal static string StripStagePath(string? rawPath, string? stage, string? domainName)
    {
        rawPath ??= "/";

        if (!CarriesStage(rawPath, stage, domainName))
        {
            return rawPath;
        }

        return rawPath.Length == stage!.Length + 1 ? "/" : rawPath.Substring(stage.Length + 1);
    }

    /// <summary>
    /// Whether <see cref="StripStagePath"/> removes <paramref name="stage"/> from
    /// <paramref name="rawPath"/>.
    /// </summary>
    internal static bool CarriesStage(string rawPath, string? stage, string? domainName) =>
        IsNamedStage(stage)
        && rawPath.Length >= stage!.Length + 1
        && rawPath[0] == '/'
        && string.CompareOrdinal(rawPath, 1, stage, 0, stage.Length) == 0
        && (rawPath.Length == stage.Length + 1 || rawPath[stage.Length + 1] == '/')
        && IsExecuteApiHost(domainName);

    /// <summary>
    /// Whether <paramref name="stage"/> is one a client names in the URL. An HTTP API's
    /// <c>$default</c> stage is served at the root.
    /// </summary>
    internal static bool IsNamedStage(string? stage) =>
        !string.IsNullOrEmpty(stage) && stage != "$default";

    /// <summary>
    /// Whether <paramref name="domainName"/> is an API's own host,
    /// <c>&lt;api-id&gt;.execute-api.&lt;region&gt;.amazonaws.com</c>, or <c>.amazonaws.com.cn</c>
    /// in the China regions.
    /// </summary>
    internal static bool IsExecuteApiHost(string? domainName)
    {
        const string Service = ".execute-api";

        if (domainName == null)
        {
            return false;
        }

        var host = domainName.AsSpan();

        if (host.EndsWith(".amazonaws.com", StringComparison.OrdinalIgnoreCase))
        {
            host = host.Slice(0, host.Length - ".amazonaws.com".Length);
        }
        else if (host.EndsWith(".amazonaws.com.cn", StringComparison.OrdinalIgnoreCase))
        {
            host = host.Slice(0, host.Length - ".amazonaws.com.cn".Length);
        }
        else
        {
            return false;
        }

        var region = host.LastIndexOf('.');

        if (region < 0 || region == host.Length - 1)
        {
            return false;
        }

        var service = host.Slice(0, region);

        if (!service.EndsWith(Service, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var apiId = service.Slice(0, service.Length - Service.Length);

        return apiId.Length > 0 && apiId.IndexOf('.') < 0;
    }

    public string Method => _method;

    /// <remarks>
    /// Decoded on a function URL and left as it arrived on an HTTP API, as
    /// <see cref="RoutedPath"/> describes. A path passed to <see cref="Clone"/> is used as given.
    /// </remarks>
    public string Path { get; }

    /// <summary>
    /// <c>/</c> and the stage's name when <see cref="RoutedPath"/> removed the stage from
    /// <c>rawPath</c>, and null otherwise. The client's URL carries it, so a link the application
    /// builds has to as well.
    /// </summary>
    internal string? StagePath
    {
        get
        {
            var stage = _proxyRequest.RequestContext?.Stage;

            return CarriesStage(
                _proxyRequest.RawPath ?? "/",
                stage,
                _proxyRequest.RequestContext?.DomainName
            )
                ? "/" + stage
                : null;
        }
    }

    /// <remarks>
    /// Defaults to JSON when the request carried no header, which is the format the overwhelming
    /// majority of callers send and what the binder would have to assume anyway.
    /// </remarks>
    public string? ContentType =>
        Headers.TryGet(KnownHeaders.ContentType, out var value) ? value : "application/json";

    /// <summary>
    /// The header as sent, or null when there is none, which means the client takes anything. It
    /// used to read as <c>application/json</c> here and nowhere else, so an operation declaring one
    /// other media type answered 406 on this host to a request that stated no preference.
    /// </summary>
    public string? Accept =>
        Headers.TryGet(KnownHeaders.Accept, out var value) ? (string?)value : null;

    public IExecutionRequestParameters? Parameters { get; set; }

    public Stream Body { get; set; }

    public IHeaderCollection Headers =>
        _headerCollection ??= new HeaderCollectionStringValues(_proxyRequest.Headers);

    IDictionary<string, StringValues> IExecutionRequest.Headers => Headers;

    /// <remarks>
    /// Payload format 2.0 hands over <c>queryStringParameters</c> already percent-decoded, so
    /// nothing here decodes a second time. That is the difference the conformance suite's decoding
    /// assertion exists to hold: a timestamp's <c>+</c>, a base64 <c>=</c> and a space have to
    /// arrive as themselves whatever the transport did to carry them, and a transport that parses
    /// its own query string is where that goes wrong.
    /// </remarks>
    public IQueryStringCollection QueryString =>
        _queryStringCollection ??= new SimpleQueryStringCollection(
            _proxyRequest.QueryStringParameters
        );

    public PathTokenCollection PathTokens { get; set; }

    /// <summary>
    /// Empty rather than null when the request carried no cookies.
    /// </summary>
    /// <remarks>
    /// Payload format 2.0 omits the field entirely in that case, so
    /// <c>APIGatewayHttpApiV2ProxyRequest.Cookies</c> is null, and handing that back through a
    /// non-nullable <see cref="IReadOnlyList{T}"/> made every caller a null reference away from
    /// failing on the ordinary case of a request without cookies.
    /// </remarks>
    public IReadOnlyList<string> Cookies =>
        _cookies ??= _proxyRequest.Cookies ?? Array.Empty<string>();

    /// <summary>
    /// Built once and shared with every fork, because a fork is the same request from the same
    /// caller. The conformance suite asserts the identity, not just the values, and caught the
    /// framework's own ASP.NET adapter getting this wrong.
    /// </summary>
    public ITransportInfo Transport => _transport ??= new LambdaHttpTransportInfo(_proxyRequest);

    /// <summary>
    /// Every argument is applied.
    /// </summary>
    /// <remarks>
    /// All five used to be accepted and discarded, so a fork could not rebind anything:
    /// <c>Clone(method: "DELETE")</c> returned a clone still reporting the original's method,
    /// because <c>Method</c> and <c>Path</c> read through to the shared proxy request. Any filter
    /// forking a chain to re-run a handler against a different method, path or header set silently
    /// re-ran it against the original.
    /// </remarks>
    public IExecutionRequest Clone(
        string? method = null,
        string? path = null,
        IDictionary<string, StringValues>? headers = null,
        IQueryStringCollection? queryString = null,
        IReadOnlyList<string>? cookies = null
    )
    {
        return new LambdaHttpRequest(
            _proxyRequest,
            Body,
            method ?? _method,
            path ?? Path,
            CloneHeaders(headers),
            queryString ?? _queryStringCollection,
            cookies ?? _cookies,
            // Shared rather than rebuilt: a fork is the same request from the same caller, and
            // rebinding its method or path says nothing about where it came from.
            Transport
        )
        {
            // Cloned, not shared: a forked chain must be able to rebind without writing through to
            // the request it was forked from.
            Parameters = Parameters?.Clone(),
            PathTokens = PathTokens,
        };
    }

    /// <summary>
    /// A supplied set replaces; otherwise the clone gets a copy of whatever this request currently
    /// has, so setting a header in a fork does not write through to the request it forked from.
    /// Null carries through as null, leaving the clone to build the same collection from the proxy
    /// request the first time it is asked.
    /// </summary>
    private IHeaderCollection? CloneHeaders(IDictionary<string, StringValues>? headers)
    {
        if (headers != null)
        {
            return new HeaderCollectionStringValues(headers);
        }

        return _headerCollection == null
            ? null
            : new HeaderCollectionStringValues(
                new Dictionary<string, StringValues>(_headerCollection)
            );
    }
}
