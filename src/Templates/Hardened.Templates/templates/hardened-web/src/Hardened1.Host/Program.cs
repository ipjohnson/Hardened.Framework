using Hardened.Shared.Runtime.Application;
using Hardened1.Host;
#if (kestrel)
using Hardened.Web.Kestrel.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
#endif
#if (lambda)
using Hardened.Aws.Lambda.Runtime.Development;
using Hardened.Aws.Lambda.Runtime.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
#endif
#if (cloudRun)
using Hardened.Gcp.CloudRun.Runtime.Hosting;
using Hardened.Web.Kestrel.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
#endif
#if (azureFunctions)
using Hardened.Azure.Functions.Runtime.Hosting;
using Microsoft.Extensions.Hosting;
#endif
#if (aspnet)
using Hardened.Web.AspNetCore.Runtime;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
// WaitForShutdownAsync is an IHost extension rather than a WebApplication member.
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
#endif

#if (!lambda && !azureFunctions)
// Listens on 5080. Override with PORT.
var port = int.TryParse(Environment.GetEnvironmentVariable("PORT"), out var configured)
    ? configured
    : 5080;
#endif

// Registered by the application, not the framework: only the application knows where its
// environment name and arguments come from. HARDENED_ENVIRONMENT names it, then DOTNET_ENVIRONMENT
// and ASPNETCORE_ENVIRONMENT. With none of them set it is "production". The launch profile and
// local.settings.json set HARDENED_ENVIRONMENT=development for a local run.
var environment = new EnvironmentImpl(arguments: args);

#if (kestrel)
var services = new ServiceCollection();

services.AddLogging(logging => logging.AddSimpleConsole(options => options.SingleLine = true));

services.AddHardenedEnvironment(environment);

new Application().PopulateServiceCollection(services);

await using var app = HardenedKestrelApplication.Create(
    services,
    kestrel => kestrel.ListenAnyIP(port)
);

// Started rather than run, so the address is printed once the server is actually listening
// rather than just before. RunAsync below sees IsStarted and waits for shutdown rather than
// starting a second time.
await app.StartAsync();

// Printed, so the address is read rather than guessed. The ASP.NET host does this for you.
var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Hardened1.Host");

logger.LogInformation("Listening on http://localhost:{Port}", port);
#if (OpenApiUi)

// Where to start, rather than an address and a guess about what is under it. Gated on the
// environment because the reference page is: printing a URL that answers 404 is worse than
// printing nothing.
if (environment.Matches("development"))
{
    logger.LogInformation("Browse http://localhost:{Port}/docs to access your API.", port);
}
#endif

await app.RunAsync();
#endif
#if (aspnet)
var builder = WebApplication.CreateBuilder(args);

// The Hardened environment decides whether the container validates scopes as it is built, as it
// does on every other host: in development a singleton that takes a scoped service fails here.
builder.Host.UseServiceProviderFactory(new HardenedServiceProviderFactory());

builder.Services.AddHardenedEnvironment(environment);

new Application().PopulateServiceCollection(builder.Services);

var app = builder.Build();

// Runs the registered startup services as well, so an IStartupService - a global filter, a
// warmed cache - runs here as it does under the Kestrel host.
app.UseHardened();

// The URL is set here rather than through builder.WebHost.UseUrls, which needs a
// Microsoft.AspNetCore.Hosting using this project does not otherwise want.
app.Urls.Add($"http://localhost:{port}");

await app.StartAsync();
#if (OpenApiUi)

// ASP.NET prints the address itself, so this adds only the part it cannot know about. Gated on the
// environment because the reference page is.
if (environment.Matches("development"))
{
    app.Logger.LogInformation("Browse http://localhost:{Port}/docs to access your API.", port);
}
#endif

await app.WaitForShutdownAsync();
#endif
#if (lambda)
// Started by the Lambda service, this does nothing and the bootstrap reads the address the service
// set. Started from an IDE or `dotnet run`, there is no such address, so this brings up the AWS
// Lambda Test Tool with its API Gateway emulator in front and sets the same variable the service
// would have. The application then answers on PORT, 5080 by default, exactly as the Kestrel host
// does - which is what makes the two hosts interchangeable to a browser.
//
// Delete it and the application still deploys; only running it locally stops working.
using var emulator = await LambdaEmulator.StartIfLocal(typeof(Application), apiGateway: true);

var services = new ServiceCollection();

// Through the Lambda logger, not the console provider. Amazon.Lambda.RuntimeSupport replaces
// Console.Out process-wide with its own writer and takes a lock on it, including to print an
// unhandled exception - which it does before reporting the invocation as failed. A console provider
// writing from its own background thread is a second party on that lock, and the two can deadlock:
// the handler's exception is never reported, and the invocation hangs until the function times out
// rather than failing fast. This provider writes through Amazon.Lambda.Core's LambdaLogger, which
// is the single-lock path, and it keeps the request id on every line.
//
// Deploy the function with its log format set to JSON. Each entry is then one JSON record, and the
// values in its message are fields of their own. A local run under the emulator above logs the same
// way. IncludeException is for a function left on Lambda's text format, where this provider leaves
// a logged exception out of the line unless told otherwise.
services.AddLogging(logging =>
    logging.AddLambdaLogger(new LambdaLoggerOptions { IncludeException = true })
);

services.AddHardenedEnvironment(environment);

new Application().PopulateServiceCollection(services);

// No server and no port. The front door is the server, and what this starts is the loop that
// reads the requests it forwards. In development the container refuses a singleton that takes a
// scoped service as it is built.
await HardenedLambdaBootstrap.Run(services.BuildHardenedServiceProvider());
#endif
#if (cloudRun)
var services = new ServiceCollection();

services.AddLogging(logging => logging.AddSimpleConsole(options => options.SingleLine = true));

services.AddHardenedEnvironment(environment);

new Application().PopulateServiceCollection(services);

// Every interface on the port above. Cloud Run sets PORT and sends to it; started by hand this is
// 5080 like every other host, so the launch profile and the README stay true.
await using var app = HardenedKestrelApplication.Create(
    services,
    kestrel => kestrel.ListenAnyIP(port)
);

await app.StartAsync();

var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Hardened1.Host");

logger.LogInformation("Listening on http://localhost:{Port}", port);
#if (OpenApiUi)

if (environment.Matches("development"))
{
    logger.LogInformation("Browse http://localhost:{Port}/docs to access your API.", port);
}
#endif

// SIGTERM is how Cloud Run retires an instance, ten seconds before SIGKILL. This waits for it and
// gives what is in flight those ten seconds.
await CloudRunHost.RunAsync(app);
#endif
#if (azureFunctions)
// No server and no port. The Functions host is the server: it starts this process as its worker,
// receives every request on the one HTTP function the generator wrote, and hands it over the
// worker channel as the worker's own request data. Started by `func start` and by Azure alike.
//
// ConfigureFunctionsWorkerDefaults and not ConfigureFunctionsWebApplication: nothing here starts
// an ASP.NET Core server, and the routes are Hardened's table behind the one function.
//
// The factory validates scopes as the container is built when the environment is development, as
// every other host does.
var host = new HostBuilder()
    .UseServiceProviderFactory(new HardenedServiceProviderFactory())
    .ConfigureFunctionsWorkerDefaults(worker => worker.UseHardened<Application>(environment))
    .Build();

host.Run();
#endif
