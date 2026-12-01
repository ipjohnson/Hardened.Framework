using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Abstract.PathTokens;
using Hardened.Requests.Runtime.Paths;

namespace Hardened.Web.Runtime.Handlers;

/// <summary>
/// A token's value as the client sent it, percent-decoded once.
/// </summary>
/// <remarks>
/// <para>
/// Kestrel decodes every escape in the path except <c>%2F</c>, so <c>Path</c> cannot say whether
/// <c>/x/a%2Fb</c> was sent as <c>a%2Fb</c>, meaning <c>a/b</c>, or as <c>a%252Fb</c>, meaning the
/// text <c>a%2Fb</c>. The request target can, and <see cref="KnownTransportKeys.RequestTargetPath"/>
/// carries it. <c>Path</c> keeps Kestrel's meaning for logging, static content and literal
/// matching, and only the values a route bound are re-read.
/// </para>
/// <para>
/// After Kestrel's decoding a <c>%</c> survives in a value only from <c>%2F</c>, an escaped percent
/// sign or an escape that is not valid. A request whose values hold none is dispatched with the
/// values the match bound, and pays for one <c>IndexOf</c> over its path.
/// </para>
/// <para>
/// Every way the request target can fail to describe <c>Path</c> keeps the values the match bound:
/// a transport that answers null, a target that decodes to another path (dot segments removed, a
/// path base, a middleware or <c>Clone(path:)</c> rewrote it, <c>*</c>, an absolute URL), and a
/// second match that reaches another handler or none.
/// </para>
/// </remarks>
public partial class WebExecutionHandlerService
{
    /// <summary>
    /// Whether a value the match bound holds a percent sign.
    /// </summary>
    /// <remarks>
    /// Every value is a slice of the path, so a path with no <c>%</c> answers without reading a
    /// value. That keeps <see cref="PathTokenCollection.Get(int)"/>, which builds a
    /// <see cref="PathToken"/>, off every request that has nothing to re-read.
    /// </remarks>
    private static bool HoldsPercent(string path, PathTokenCollection pathTokens)
    {
        if (pathTokens.Count == 0 || path.IndexOf('%') < 0)
        {
            return false;
        }

        for (var i = 0; i < pathTokens.Count; i++)
        {
            if (pathTokens.Get(i).TokenValue.IndexOf('%') >= 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The values <paramref name="match"/> binds from the request target, or
    /// <paramref name="pathTokens"/> when the target cannot be trusted to describe this request.
    /// </summary>
    private PathTokenCollection AsSent(
        IExecutionContext context,
        RequestHandlerInfo match,
        PathTokenCollection pathTokens,
        bool alternative
    )
    {
        var sent = context.Request.Transport.Get(KnownTransportKeys.RequestTargetPath);

        if (
            sent == null
            || !string.Equals(
                PathDecoder.Decode(sent),
                context.Request.Path,
                StringComparison.Ordinal
            )
        )
        {
            return pathTokens;
        }

        // Each %2F in this stands for a / inside a segment and each %25 for a %, so the route
        // splits it into the segments the client meant.
        var encoded = PathDecoder.DecodeLeavingPercentEncoded(sent);

        if (alternative)
        {
            // Never null: decoding only shortens, and the path had an alternative.
            encoded = Alternative(encoded)!;
        }

        string? ignored = null;
        var reread = default(PathTokenCollection);
        RequestHandlerInfo? second;

        try
        {
            second = Match(context, encoded, ref ignored, ref reread);
        }
        catch (Exception)
        {
            // The first match built this handler. Another provider failing on a path the client
            // never sent is not this request's error.
            return pathTokens;
        }

        // A constraint can tell the two forms apart, {code:length(3)} among them, and so can a
        // literal that holds a percent sign. Either way the route that answered was chosen by
        // Path, and its values stay as Path gave them.
        if (
            second?.Handler == null
            || !ReferenceEquals(second.Handler, match.Handler)
            || reread.Count != pathTokens.Count
        )
        {
            return pathTokens;
        }

        var catchAll = CatchAllIndex(match.Handler!.HandlerInfo.Path, pathTokens.Count);

        for (var i = 0; i < reread.Count; i++)
        {
            reread.SetValue(
                i,
                i == catchAll
                    ? pathTokens.Get(i).TokenValue
                    : UnescapeSeparatorAndPercent(reread.Get(i).TokenValue)
            );
        }

        return reread;
    }

    /// <summary>
    /// The position of the route's catch-all token, which is always its last, or -1.
    /// </summary>
    /// <remarks>
    /// A catch-all keeps the value <c>Path</c> gave it. Its separators are already separators, the
    /// link generator writes one unescaped, and static content reads the path by the same rule.
    /// </remarks>
    private static int CatchAllIndex(string template, int count) =>
        template.IndexOf("{*", StringComparison.Ordinal) >= 0 ? count - 1 : -1;

    /// <summary>
    /// <paramref name="value"/> with each <c>%2F</c> made <c>/</c> and each <c>%25</c> made
    /// <c>%</c>, in one pass, so <c>%252F</c> becomes <c>%2F</c> and not <c>/</c>.
    /// </summary>
    /// <remarks>
    /// Every other escape was decoded already or is not valid, and one that is not valid, such as
    /// <c>%zz</c>, stays as written.
    /// </remarks>
    private static string UnescapeSeparatorAndPercent(string value)
    {
        var first = value.IndexOf('%');

        if (first < 0)
        {
            return value;
        }

        var buffer = new char[value.Length];

        value.CopyTo(0, buffer, 0, first);

        var written = first;

        for (var index = first; index < value.Length; index++)
        {
            var character = value[index];

            if (character == '%' && index + 2 < value.Length && value[index + 1] == '2')
            {
                var low = value[index + 2];

                if (low is 'F' or 'f' or '5')
                {
                    buffer[written++] = low == '5' ? '%' : '/';
                    index += 2;

                    continue;
                }
            }

            buffer[written++] = character;
        }

        return new string(buffer, 0, written);
    }
}
