using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Primitives;
using VerificationGlue;
using VerificationGlue.Data;

namespace Hardened.IntegrationTests.WebApp.SUT.Tests.Controllers;

/// <summary>
/// Free text from the Big List of Naughty Strings, sent to each echo route of
/// <c>BindingController</c> escaped the way a client must for its location, comes back as it was
/// sent.
/// </summary>
/// <remarks>
/// <para>
/// Each test sends every title of one generated <see cref="HostileText"/>. A failure record gives
/// the seed and a <c>--vg-seed</c> line that sends the same titles again.
/// </para>
/// <para>
/// A title the location cannot carry is left out by the predicate for that location, and the
/// predicate says why.
/// </para>
/// </remarks>
public class HostileBindingTests
{
    [VerifyTest]
    public async Task APathTokenEchoesHostileText(
        ITestWebApp app,
        [Generate(Profile = Profiles.Hostile)] HostileText text
    )
    {
        using var scope = VerifyScope.Begin();

        foreach (var title in text.Titles.Where(CanBeASegment))
        {
            await Echoes(app, "/binding/path/" + Uri.EscapeDataString(title), title);
        }
    }

    [VerifyTest]
    public async Task TwoPathTokensEchoHostileText(
        ITestWebApp app,
        [Generate(Profile = Profiles.Hostile)] HostileText text
    )
    {
        using var scope = VerifyScope.Begin();

        var titles = text.Titles.Where(CanBeASegment).ToList();

        for (var i = 0; i + 1 < titles.Count; i += 2)
        {
            var first = titles[i];
            var second = titles[i + 1];

            await Echoes(
                app,
                $"/binding/pair/{Uri.EscapeDataString(first)}/{Uri.EscapeDataString(second)}",
                $"{first}:{second}"
            );
        }
    }

    /// <summary>
    /// A catch-all binds the path after its prefix, so a client writes each <c>/</c> of the value
    /// as a separator and escapes each segment between them.
    /// </summary>
    [VerifyTest]
    public async Task ACatchAllTokenEchoesHostileText(
        ITestWebApp app,
        [Generate(Profile = Profiles.Hostile)] HostileText text
    )
    {
        using var scope = VerifyScope.Begin();

        foreach (var title in text.Titles.Where(CanBeACatchAll))
        {
            var path = string.Join('/', title.Split('/').Select(Uri.EscapeDataString));

            await Echoes(app, "/binding/files/" + path, title);
        }
    }

    [VerifyTest]
    public async Task AQueryValueEchoesHostileText(
        ITestWebApp app,
        [Generate(Profile = Profiles.Hostile)] HostileText text
    )
    {
        using var scope = VerifyScope.Begin();

        foreach (var title in text.Titles)
        {
            await Echoes(app, "/binding/query?name=" + Uri.EscapeDataString(title), title);
        }
    }

    /// <summary>
    /// Each title alone, then every title as a repeated key in one request.
    /// </summary>
    [VerifyTest]
    public async Task AQueryListEchoesHostileText(
        ITestWebApp app,
        [Generate(Profile = Profiles.Hostile)] HostileText text
    )
    {
        using var scope = VerifyScope.Begin();

        var titles = text.Titles.Where(CanBeAListItem).ToList();

        foreach (var title in titles)
        {
            await Echoes(app, "/binding/query-list?symbols=" + Uri.EscapeDataString(title), title);
        }

        if (titles.Count > 0)
        {
            var query = string.Join(
                '&',
                titles.Select(title => "symbols=" + Uri.EscapeDataString(title))
            );

            await Echoes(app, "/binding/query-list?" + query, string.Join('|', titles));
        }
    }

    /// <summary>
    /// Each title alone, then every title as a repeated header line in one request.
    /// </summary>
    [VerifyTest]
    public async Task AHeaderListEchoesHostileText(
        ITestWebApp app,
        [Generate(Profile = Profiles.Hostile)] HostileText text
    )
    {
        using var scope = VerifyScope.Begin();

        var titles = text.Titles.Where(CanBeAListItem).Where(CanBeAFieldValue).ToList();

        foreach (var title in titles)
        {
            await Echoes(
                app,
                "/binding/header-list",
                title,
                request => request.Headers["X-Tag"] = title,
                $"X-Tag: {title}"
            );
        }

        if (titles.Count > 0)
        {
            await Echoes(
                app,
                "/binding/header-list",
                string.Join('|', titles),
                request => request.Headers["X-Tag"] = new StringValues(titles.ToArray()),
                $"X-Tag: {string.Join(" / ", titles)}"
            );
        }
    }

    /// <summary>
    /// A cookie value is sent as it is. The binder decodes nothing, so there is no escape a client
    /// could apply that the handler would undo.
    /// </summary>
    [VerifyTest]
    public async Task ACookieEchoesHostileText(
        ITestWebApp app,
        [Generate(Profile = Profiles.Hostile)] HostileText text
    )
    {
        using var scope = VerifyScope.Begin();

        foreach (var title in text.Titles.Where(CanBeACookieValue))
        {
            await Echoes(
                app,
                "/binding/cookie",
                title,
                request => request.Headers["Cookie"] = "session=" + title,
                $"Cookie: session={title}"
            );
        }
    }

    /// <summary>
    /// RFC 3986 removes a <c>.</c> or <c>..</c> segment before the request is sent, and Kestrel
    /// removes one it receives. <c>.</c> is unreserved, so <c>%2E</c> is the same character and
    /// escaping does not keep it.
    /// </summary>
    private static bool CanBeASegment(string value) => value is not ("." or "..");

    /// <summary>
    /// Each <c>/</c> of the value is a separator, and a dot segment between two of them is removed
    /// as it is for one token.
    /// </summary>
    private static bool CanBeACatchAll(string value) => value.Split('/').All(CanBeASegment);

    /// <summary>
    /// The list binder splits each value on <c>,</c>, which is how <c>?symbols=EUR,GBP</c> and the
    /// joined header bind as a list, and it trims each item.
    /// </summary>
    private static bool CanBeAListItem(string value) => !value.Contains(',') && !IsTrimmed(value);

    /// <summary>
    /// RFC 9110 section 5.5 allows a field value no control character but a tab.
    /// </summary>
    private static bool CanBeAFieldValue(string value) =>
        !value.Any(character => character == '\x7F' || (character < ' ' && character != '\t'));

    /// <summary>
    /// A <c>;</c> ends the pair, and the binder trims the value.
    /// </summary>
    private static bool CanBeACookieValue(string value) =>
        !value.Contains(';') && CanBeAFieldValue(value) && !IsTrimmed(value);

    /// <summary>
    /// A space or a tab at either end is optional white space, which RFC 9110 section 5.6.1 and
    /// RFC 6265 section 5.2 strip.
    /// </summary>
    private static bool EndsInSpaceOrTab(string value) =>
        value[0] is ' ' or '\t' || value[^1] is ' ' or '\t';

    /// <summary>
    /// Excluded for #685: the list and cookie binders trim every white space character at either
    /// end, such as U+00A0 and U+2029, where only a space or a tab is optional white space.
    /// </summary>
    private static bool EndsInOtherWhiteSpace(string value) =>
        char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]);

    private static bool IsTrimmed(string value) =>
        EndsInSpaceOrTab(value) || EndsInOtherWhiteSpace(value);

    private static async Task Echoes(
        ITestWebApp app,
        string target,
        string expected,
        Action<TestWebRequest>? request = null,
        string? sent = null
    )
    {
        var because = sent == null ? $"GET {target}" : $"GET {target} with {sent}";

        var response = await app.Get(target, request);

        response.StatusCode.Should().Be(200, because);

        if (response.StatusCode == 200)
        {
            response.Deserialize<string>().Should().Be(expected, because);
        }
    }
}

/// <summary>
/// The free text each test sends. The hostile profile draws a title from the Big List of Naughty
/// Strings, and <c>[Required]</c> leaves out the empty string and white space alone.
/// </summary>
public sealed class HostileText
{
    public const int Count = 32;

    [MinLength(Count), MaxLength(Count)]
    public List<HostileTitle> Items { get; set; } = [];

    public IEnumerable<string> Titles => Items.Select(item => item.Title);
}

public sealed class HostileTitle
{
    [Required]
    public string Title { get; set; } = "";
}
