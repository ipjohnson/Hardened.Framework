using System.Buffers;
using System.Text;

namespace Hardened.Requests.Runtime.Paths;

/// <summary>
/// Percent-decodes a raw request path by the rule Kestrel applies before the pipeline sees it.
/// </summary>
/// <remarks>
/// <para>
/// A host that receives the path as the client wrote it decodes it here, so a handler reads the
/// same path whichever host served the request. The rule was measured on Kestrel 8.0.31 over a
/// raw socket, and <c>EncodedPathOverASocketTests</c> keeps measuring it:
/// </para>
/// <code>
/// /echo/a%2Fb        -> /echo/a%2Fb     the one escape that stays, in either case
/// /echo/a%252Fb      -> /echo/a%2Fb     decoded once, not twice
/// /echo/a%25b        -> /echo/a%b
/// /echo/caf%C3%A9    -> /echo/café      bytes become characters as UTF-8
/// /echo/%20          -> "/echo/ "
/// /echo/a%5Cb        -> /echo/a\b
/// /echo/a%3Fb        -> /echo/a?b
/// /echo/a%23b        -> /echo/a#b
/// /echo/a+b          -> /echo/a+b       a plus is a plus in a path
/// /echo/%FF          -> /echo/%FF       an escape that is not valid UTF-8 is left as written
/// /echo/a%zz         -> /echo/a%zz      not an escape at all
/// /echo/a%           -> /echo/a%
/// /echo/a%2          -> /echo/a%2
/// </code>
/// <para>
/// <c>%2F</c> stays because decoding it would put a separator inside a segment and change how
/// many segments the path has. <see cref="Uri.UnescapeDataString(string)"/> decodes it, which is
/// why this is written out rather than delegated. An invalid UTF-8 sequence is copied as written
/// up to the escape that made it invalid, and decoding resumes there, which is what Kestrel's
/// <c>UrlDecoder</c> does. <see cref="Encoding.UTF8"/> would write U+FFFD instead.
/// </para>
/// <para>
/// Two things Kestrel does are not done here. Kestrel answers <c>%00</c> with 400 before the
/// application runs, and this decodes it to U+0000. Kestrel removes dot segments after decoding,
/// so <c>/echo/a/../b%2Fc</c> reaches the pipeline as <c>/echo/b%2Fc</c> and
/// <c>/echo/%2E%2E/b</c> as <c>/b</c>, and this removes none. Both leave <c>/echo//b</c> alone.
/// </para>
/// <para>
/// A path with no <c>%</c> is returned as the same instance, and so is a path in which nothing
/// decoded.
/// </para>
/// </remarks>
public static class PathDecoder
{
    private const int StackLimit = 256;

    /// <summary>
    /// Decodes <paramref name="path"/> the way Kestrel does, leaving <c>%2F</c> encoded.
    /// </summary>
    public static string Decode(string path) => Decode(path, leavePercentEncoded: false);

    /// <summary>
    /// Decodes <paramref name="path"/> the way <see cref="Decode(string)"/> does, and also leaves
    /// <c>%25</c> encoded.
    /// </summary>
    /// <remarks>
    /// In the result every <c>%2F</c> stands for a <c>/</c> inside a segment and every <c>%25</c>
    /// for a <c>%</c>. Splitting on <c>/</c> first and unescaping those two afterwards gives each
    /// segment as the client meant it, which <see cref="Decode(string)"/> cannot: there
    /// <c>a%252Fb</c> and <c>a%2Fb</c> arrive as the same text.
    /// </remarks>
    public static string DecodeLeavingPercentEncoded(string path) =>
        Decode(path, leavePercentEncoded: true);

    private static string Decode(string path, bool leavePercentEncoded)
    {
        var first = path.IndexOf('%');

        if (first < 0)
        {
            return path;
        }

        // Never longer than the input: an escape is three characters for one byte, and a UTF-8
        // sequence of n bytes is at most two UTF-16 characters.
        char[]? rented = null;
        Span<char> buffer =
            path.Length <= StackLimit
                ? stackalloc char[StackLimit]
                : (rented = ArrayPool<char>.Shared.Rent(path.Length));

        try
        {
            path.AsSpan(0, first).CopyTo(buffer);

            var written = first;
            var index = first;
            var decoded = false;

            while (index < path.Length)
            {
                if (path[index] != '%')
                {
                    buffer[written++] = path[index++];

                    continue;
                }

                var end = index;

                if (TryDecodeSequence(path, ref end, leavePercentEncoded, out var rune))
                {
                    written += rune.EncodeToUtf16(buffer.Slice(written));
                    decoded = true;
                }
                else
                {
                    path.AsSpan(index, end - index).CopyTo(buffer.Slice(written));
                    written += end - index;
                }

                index = end;
            }

            return decoded ? new string(buffer.Slice(0, written)) : path;
        }
        finally
        {
            if (rented != null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    /// <summary>
    /// Reads one UTF-8 sequence of escapes starting at <paramref name="index"/>, which is left at
    /// the first character not part of it. On failure that character is where decoding resumes,
    /// and everything before it is copied as written.
    /// </summary>
    private static bool TryDecodeSequence(
        string path,
        ref int index,
        bool leavePercentEncoded,
        out Rune rune
    )
    {
        rune = default;

        var lead = Unescape(path, index, leavePercentEncoded);

        if (lead < 0)
        {
            index++;

            return false;
        }

        index += 3;

        if (lead < 0x80)
        {
            rune = new Rune(lead);

            return true;
        }

        int value;
        int trailing;
        int minimum;

        if ((lead & 0xE0) == 0xC0)
        {
            value = lead & 0x1F;
            trailing = 1;
            minimum = 0x80;
        }
        else if ((lead & 0xF0) == 0xE0)
        {
            value = lead & 0x0F;
            trailing = 2;
            minimum = 0x800;
        }
        else if ((lead & 0xF8) == 0xF0)
        {
            value = lead & 0x07;
            trailing = 3;
            minimum = 0x10000;
        }
        else
        {
            return false;
        }

        for (; trailing > 0; trailing--)
        {
            var next = Unescape(path, index, leavePercentEncoded);

            if (next < 0 || (next & 0xC0) != 0x80)
            {
                return false;
            }

            value = (value << 6) | (next & 0x3F);
            index += 3;
        }

        // An overlong form, a surrogate, or a value past U+10FFFF.
        if (value < minimum || !Rune.IsValid(value))
        {
            return false;
        }

        rune = new Rune(value);

        return true;
    }

    /// <summary>
    /// The byte the escape at <paramref name="index"/> stands for, or -1 when there is no escape
    /// there or it is one that stays encoded.
    /// </summary>
    private static int Unescape(string path, int index, bool leavePercentEncoded)
    {
        if (index + 2 >= path.Length || path[index] != '%')
        {
            return -1;
        }

        var high = Hex(path[index + 1]);
        var low = Hex(path[index + 2]);

        if (high < 0 || low < 0)
        {
            return -1;
        }

        var value = (high << 4) | low;

        if (value == '/' || (leavePercentEncoded && value == '%'))
        {
            return -1;
        }

        return value;
    }

    private static int Hex(char character) =>
        character switch
        {
            >= '0' and <= '9' => character - '0',
            >= 'a' and <= 'f' => character - 'a' + 10,
            >= 'A' and <= 'F' => character - 'A' + 10,
            _ => -1,
        };
}
