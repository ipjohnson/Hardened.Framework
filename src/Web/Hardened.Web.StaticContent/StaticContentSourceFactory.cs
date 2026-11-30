using DependencyModules.Runtime.Attributes;

namespace Hardened.Web.StaticContent;

/// <summary>
/// Chooses the <see cref="IStaticContentSource"/>: the manifest when the build produced one, the
/// directory otherwise.
/// </summary>
/// <remarks>
/// <para>
/// One registration that decides, rather than two racing, because which source an application gets
/// is a property of whether it declared <c>&lt;HardenedStaticContent&gt;</c> items. That is only
/// knowable once the container is built and the generated manifest, if any, has registered itself.
/// </para>
/// <para>
/// <c>Try</c>, so an application's own <see cref="IStaticContentSource"/> wins. Neither source
/// has a registration of its own, so DependencyModules registers each <c>Func</c> as generated code
/// that builds the source with <c>new</c>. Only the chosen one is built.
/// </para>
/// </remarks>
internal static class StaticContentSourceFactory
{
    [SingletonService(Using = RegistrationType.Try)]
    internal static IStaticContentSource Create(
        IStaticContentManifest? manifest,
        Func<ManifestContentSource> manifestSource,
        Func<FileSystemContentSource> fileSystemSource
    ) => manifest != null ? manifestSource() : fileSystemSource();
}
