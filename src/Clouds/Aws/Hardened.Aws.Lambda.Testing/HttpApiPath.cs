using System.Text;

namespace Hardened.Aws.Lambda.Testing;

/// <summary>
/// The <c>rawPath</c> an API Gateway HTTP API delivers for the path a client sent.
/// </summary>
/// <remarks>
/// <para>
/// AWS does not document it. The rule is fitted to the captures in hotsock/voker pull request 8
/// (us-west-2, September 2026), where a client sent <c>/capture/&lt;suffix&gt;</c>:
/// </para>
/// <code>
/// slash%2Fvalue        -> slash/value      decoded, %2F included
/// literal%252Fvalue    -> literal/value    decoded twice
/// triple%25252Fvalue   -> triple%2Fvalue   and not a third time
/// question%3Fvalue     -> question         a ? the first decode made ends the path
/// literal%253Fvalue    -> literal?value    one the second decode made does not
/// percent%25done       -> 400              the second decode met %do, and nothing was invoked
/// percent%25ab         -> percent�         a byte that is not UTF-8 becomes U+FFFD
/// plus%2Bvalue         -> plus+value
/// unicode-%CE%BB       -> unicode-λ
/// double//slash        -> double/slash
/// dot/../value         -> value
/// </code>
/// <para>
/// Three things are guesses, because nothing captured them. An escape that is not two hex digits in
/// the path as sent answers 400, as one made by the first decode does. Empty, <c>.</c> and
/// <c>..</c> segments are removed from the path as sent and not after decoding, so
/// <c>%2E%2E</c> and <c>%2F%2F</c> reach the function. A trailing <c>/</c> is kept.
/// </para>
/// </remarks>
internal static class HttpApiPath
{
    /// <summary>
    /// What <c>rawPath</c> holds for <paramref name="sent"/>, or null when API Gateway answers 400
    /// without invoking the function.
    /// </summary>
    public static string? Deliver(string sent)
    {
        var once = Decode(Normalize(sent));

        if (once == null)
        {
            return null;
        }

        var query = once.IndexOf('?');

        if (query >= 0)
        {
            once = once.Substring(0, query);
        }

        return Decode(once);
    }

    private static string Normalize(string path)
    {
        var segments = new List<string>();

        foreach (var segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (segments.Count > 0)
                {
                    segments.RemoveAt(segments.Count - 1);
                }

                continue;
            }

            segments.Add(segment);
        }

        var normalized = "/" + string.Join("/", segments);

        return segments.Count > 0 && path.EndsWith('/') ? normalized + "/" : normalized;
    }

    /// <summary>
    /// Every escape decoded, <c>%2F</c> among them, or null when one is not two hex digits.
    /// </summary>
    private static string? Decode(string text)
    {
        if (text.IndexOf('%') < 0)
        {
            return text;
        }

        var bytes = new List<byte>(text.Length);
        var index = 0;

        while (index < text.Length)
        {
            if (text[index] != '%')
            {
                var next = text.IndexOf('%', index);
                var end = next < 0 ? text.Length : next;

                bytes.AddRange(Encoding.UTF8.GetBytes(text.Substring(index, end - index)));
                index = end;

                continue;
            }

            if (
                index + 2 >= text.Length
                || !char.IsAsciiHexDigit(text[index + 1])
                || !char.IsAsciiHexDigit(text[index + 2])
            )
            {
                return null;
            }

            bytes.Add(Convert.ToByte(text.Substring(index + 1, 2), 16));
            index += 3;
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}
