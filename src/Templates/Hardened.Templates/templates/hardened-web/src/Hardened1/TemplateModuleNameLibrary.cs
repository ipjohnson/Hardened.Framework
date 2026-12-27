using Hardened.Shared.Runtime.Attributes;
using Hardened.Web.Runtime.DependencyInjection;
#if (codeFirst)
using System.Text.Json.Serialization.Metadata;
using DependencyModules.Runtime.Interfaces;
using Hardened.Web.Runtime.Attributes;
using Hardened.Web.Runtime.OpenApi;
using Microsoft.Extensions.DependencyInjection;
#endif

#if (messagePack)
using Hardened.Requests.Abstract.Attributes;
using Hardened.Requests.Serializers.MessagePack;
#endif

namespace Hardened1;

/// <summary>
/// The library module: this assembly's handlers, services and URL space.
/// </summary>
/// <remarks>
/// The host imports it with the single generated [TemplateModuleNameLibrary] attribute. partial is not
/// optional - the generator writes the other half.
/// </remarks>
[HardenedModule]
[HardenedWebModule]
#if (messagePack)
// Registers the MessagePack reader and writer. Importing it changes what no operation answers:
// the serializer registers under application/x-msgpack and is asked only where an operation
// declares that media type, which the handlers below do with [Produces].
[MessagePackSerializerLibrary]
// And failures answer JSON, whatever the request negotiated. One answer for the whole service.
//
// This exists for the client. Refit carries an error response's content as a string, so a binary
// error body is decoded and re-encoded before its deserializer is asked for it and arrives as
// replacement characters - a Refit client of a MessagePack service can read every success body and
// no error body. Sending text is the only thing a service can do about that.
//
// Drop the line to answer refusals as MessagePack too. The published document follows either way:
// with it, an error response declares JSON and nothing else.
[JsonErrorBodies]
#endif
#if (codeFirst)
// This assembly's URL space. Every route below it is relative to this.
[BasePath("/todos")]
// The address the document lists under servers, which is where a client generated from it sends
// by default and what keeps Kiota from warning that there is none. A deployment adds its own.
[Server("http://localhost:5080", "Local")]
// Embeds the document the build wrote from this assembly's routes, and serves it at
// /openapi.json.
//
// Here rather than on the host module, and that is not a style choice. The generator writes the
// document from the routes in the compilation the attribute sits in, and the host declares none -
// so on the host it emits "paths": {} and serves an empty document with no diagnostic. Worse, with
// the attribute on both, the empty one shadows this one.
//
// Spec-first applications do not use this at all: their document is a build input, published by
// PublishUrl on the spec item instead.
[Enable<OpenApiDocumentPublishing>]
public partial class TemplateModuleNameLibrary : IServiceCollectionConfiguration
{
    /// <summary>
    /// Says how this application's types are written, ahead of reflection.
    /// </summary>
    /// <remarks>
    /// One registration, read by every JSON serializer in the pipeline - the request body, the
    /// response body, and a streamed item. Enums are not configured here: the build writes a
    /// converter for each enum the handlers reach, including one declared in a library project,
    /// and registers it alongside this - see <see cref="TemplateModuleNameJsonContext"/> and
    /// [JsonEnumNaming].
    ///
    /// A resolver the container does not know about is a resolver the serializers never ask, and
    /// nothing reports that - so this line is the difference between a configured context and a
    /// decorative one.
    /// </remarks>
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IJsonTypeInfoResolver>(TemplateModuleNameJsonContext.Default);
    }
}
#else
public partial class TemplateModuleNameLibrary;
#endif
