using Hardened.IntegrationTests.OpenApi.SUT;
using Hardened.Shared.Testing.Attributes;
using Hardened.Web.AspNetCore.Testing;
using Hardened.Web.Kestrel.Testing;
using Hardened.Web.Testing;

[assembly: WebTesting]
[assembly: HardenedTestEntryPoint(typeof(OpenApiTestApp))]

// The two hosts. After these, [KestrelRuntime] or [AspNetCoreRuntime] on a test runs that test on
// a real socket.
[assembly: KestrelTesting]
[assembly: AspNetCoreTesting]
