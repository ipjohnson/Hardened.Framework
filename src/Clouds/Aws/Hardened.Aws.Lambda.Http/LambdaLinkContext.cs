using Hardened.Web.Runtime.Links;
using Microsoft.Extensions.Options;

namespace Hardened.Aws.Lambda.Http;

/// <summary>
/// The link context on Lambda: the configured one, with the stage the request came through when
/// configuration names no base path.
/// </summary>
/// <remarks>
/// <para>
/// Scoped, because the stage belongs to the request. A function is deployed to every stage at
/// once, so no setting can name it. <see cref="StageLinkMiddleware"/> fills
/// <see cref="StagePath"/> from the request before the handler runs.
/// </para>
/// <para>
/// A configured <c>BasePath</c> wins over the stage. An application behind a mapping this adapter
/// cannot see, such as CloudFront in front of the <c>execute-api</c> host, sets the base path the
/// client actually calls.
/// </para>
/// </remarks>
internal sealed class LambdaLinkContext : ILinkContext
{
    private readonly string _configuredBasePath;

    public LambdaLinkContext(IOptions<ILinkConfiguration>? configuration)
    {
        var value = configuration?.Value;

        // Trimmed as LinkContext trims it, so "/prod/" and "/prod" build the same link.
        _configuredBasePath = value?.BasePath.TrimEnd('/') ?? "";
        Scheme = value?.Scheme;
        Host = value?.Host;
    }

    /// <summary>
    /// <c>/</c> and the stage's name, or null when the client's URL carried no stage.
    /// </summary>
    public string? StagePath { get; set; }

    public string BasePath =>
        _configuredBasePath.Length > 0 ? _configuredBasePath : StagePath ?? "";

    public string? Scheme { get; }

    public string? Host { get; }

    public string Resolve(string path)
    {
        var basePath = BasePath;

        return basePath.Length == 0 ? path : basePath + path;
    }

    public string Absolute(string path)
    {
        var resolved = Resolve(path);

        return string.IsNullOrEmpty(Scheme) || string.IsNullOrEmpty(Host)
            ? resolved
            : Scheme + "://" + Host + resolved;
    }
}
