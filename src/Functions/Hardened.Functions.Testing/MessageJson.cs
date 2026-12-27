using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Hardened.Requests.Runtime.Configuration;
using Hardened.Shared.Runtime.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hardened.Functions.Testing;

/// <summary>
/// The options a test delivery writes a message with: the application's own.
/// </summary>
/// <remarks>
/// <para>
/// A delivery stands in for a publisher, and a publisher writes what the application's document
/// publishes. So the options are the ones the application's response serializer writes with, and
/// every <see cref="IJsonTypeInfoResolver"/> the application registered is ahead of reflection. The
/// generated enum converters are among them, so an enum goes out as the string the document
/// declares.
/// </para>
/// <para>
/// The deliveries used fixed camelCase options with no resolvers, which wrote an enum as its
/// ordinal. A handler that bound the ordinal passed under test and refused every message a real
/// publisher sent.
/// </para>
/// </remarks>
public static class MessageJson
{
    /// <summary>
    /// The application's serializer options and resolvers, as <paramref name="provider"/> holds
    /// them.
    /// </summary>
    /// <remarks>
    /// A copy, because the configured instance is the application's and is locked once its
    /// serializer has used it.
    /// </remarks>
    public static JsonSerializerOptions For(IServiceProvider provider)
    {
        var configured = provider
            .GetService<IOptions<IJsonSerializerConfiguration>>()
            ?.Value.SerializeOptions;

        var options =
            configured == null
                ? new JsonSerializerOptions(JsonSerializerDefaults.Web)
                : new JsonSerializerOptions(configured);

        return JsonTypeInfoLookup.WithResolvers(
            options,
            provider.GetServices<IJsonTypeInfoResolver>()
        );
    }
}
