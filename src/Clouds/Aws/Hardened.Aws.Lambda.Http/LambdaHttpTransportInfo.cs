using Amazon.Lambda.APIGatewayEvents;
using Hardened.Requests.Abstract.Execution;

namespace Hardened.Aws.Lambda.Http;

/// <summary>
/// The connection, as the event describes it.
/// </summary>
/// <remarks>
/// <para>
/// <b>This transport answers <see cref="KnownTransportKeys.ClientAddress"/> better than a
/// self-hosted one can.</b> The front door terminates the connection and reports
/// <c>requestContext.http.sourceIp</c> as the caller it saw, so the address here is already the
/// client behind the intermediary, which is exactly what the convention asks for. Kestrel has to
/// answer with its socket peer and wait for a forwarded-headers filter to correct it; there is
/// nothing to correct here.
/// </para>
/// <para>
/// <b><see cref="KnownTransportKeys.NetworkPeerAddress"/> is deliberately absent.</b> The immediate
/// peer of this process is the front door itself, and the function is never told its address. Null
/// is the honest answer, and answering with the source IP would claim an observation nothing made.
/// </para>
/// <para>
/// <b><see cref="KnownTransportKeys.RequestTargetPath"/> is answered for a function URL only.</b>
/// A function URL's <c>rawPath</c> is the path as the client sent it, so routing can read a token
/// holding <c>%2F</c> or <c>%25</c> from it. An HTTP API's <c>rawPath</c> was decoded by API
/// Gateway: <c>%2F</c> and <c>%252F</c> both arrive as <c>/</c>, and no field of the event holds
/// what the client sent. That front door answers null, and a token keeps the value the path gave
/// it. Decoding its <c>rawPath</c> again would turn a client's <c>%252541</c> into <c>A</c>.
/// </para>
/// <para>
/// The bag takes any key, so AWS-specific facts - the request id, the stage, the api id -
/// can be published here without a change to the framework. Left out because the request id is
/// already the correlation id, the stage reaches links through
/// <see cref="LambdaHttpRequest.StagePath"/>, and the api id has no consumer.
/// </para>
/// </remarks>
public sealed class LambdaHttpTransportInfo : ITransportInfo
{
    private static readonly string[] KeyList =
    [
        KnownTransportKeys.ClientAddress,
        KnownTransportKeys.ServerAddress,
        KnownTransportKeys.NetworkProtocolVersion,
        KnownTransportKeys.UrlScheme,
        KnownTransportKeys.RequestTargetPath,
    ];

    private readonly APIGatewayHttpApiV2ProxyRequest _request;

    public LambdaHttpTransportInfo(APIGatewayHttpApiV2ProxyRequest request)
    {
        _request = request;
    }

    public IReadOnlyList<string> Keys => KeyList;

    public string? Get(string key) =>
        key switch
        {
            KnownTransportKeys.ClientAddress => Empty(_request.RequestContext?.Http?.SourceIp),

            KnownTransportKeys.ServerAddress => Empty(_request.RequestContext?.DomainName),

            // "HTTP/1.1" on the event; the convention wants the version alone.
            KnownTransportKeys.NetworkProtocolVersion => Version(
                _request.RequestContext?.Http?.Protocol
            ),

            // Neither API Gateway nor a function URL serves plaintext, so this is not read off
            // the request - there is nothing on it that could say otherwise.
            KnownTransportKeys.UrlScheme => "https",

            // Without the stage, as Path has it, so that decoding this gives Path.
            KnownTransportKeys.RequestTargetPath => LambdaHttpRequest.IsFunctionUrl(
                _request.RequestContext?.DomainName
            )
                ? LambdaHttpRequest.StripStagePath(
                    _request.RawPath,
                    _request.RequestContext?.Stage,
                    _request.RequestContext?.DomainName
                )
                : null,

            _ => null,
        };

    /// <summary>
    /// Null for an absent value, because the framework contract is null rather than empty.
    /// </summary>
    /// <remarks>
    /// The proxy request is deserialized from JSON, so a field the sender omitted arrives as null
    /// and a field it sent empty arrives as "". Both mean the same thing here.
    /// </remarks>
    private static string? Empty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static string? Version(string? protocol)
    {
        if (string.IsNullOrEmpty(protocol))
        {
            return null;
        }

        var slash = protocol!.IndexOf('/');

        return slash > -1 ? protocol.Substring(slash + 1) : protocol;
    }
}
