using Hardened.Shared.Runtime.Attributes;
using Hardened.Web.Runtime.Attributes;
using Hardened.Web.Runtime.DependencyInjection;
using Hardened.Web.Runtime.OpenApi;

namespace Hardened.IntegrationTests.Responses.SUT;

[HardenedModule]
[HardenedWebModule]
[Enable<OpenApiDocumentPublishing>]
[BasePath("/responses")]
public partial class ResponsesLibrary;
