#if (aws)
using Hardened.Aws.Lambda.Runtime.Development;
using Hardened.Aws.Lambda.Runtime.Hosting;
using Hardened.Shared.Runtime.Application;
using Hardened1;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// The whole of the entry point. Nothing here names the trigger: the handler's attribute decided
// which adapter got registered, and this starts the loop that feeds it.

// Registered by the application, not the framework: only the application knows where its
// environment name and arguments come from. HARDENED_ENVIRONMENT names it, then DOTNET_ENVIRONMENT
// and ASPNETCORE_ENVIRONMENT. With none of them set it is "production". The launch profile sets
// HARDENED_ENVIRONMENT=development for a local run. Built before the emulator starts, so the name
// is read from the process as it was launched.
var environment = new EnvironmentImpl(arguments: args);

// Started by the Lambda service, this does nothing and the bootstrap reads the address the service
// set. Started from an IDE or `dotnet run`, there is no such address, so this brings up the AWS
// Lambda Test Tool and sets the same variable the service would have - which is what puts F5 on
// the process Lambda would have started, with no second project and no local branch below.
//
// Delete it and the function still deploys; only running it locally stops working.
using var emulator = await LambdaEmulator.StartIfLocal(typeof(Application));

var services = new ServiceCollection();

// Through the Lambda logger, not the console provider. Amazon.Lambda.RuntimeSupport replaces
// Console.Out process-wide with its own writer and takes a lock on it, including to print an
// unhandled exception - which it does before reporting the invocation as failed. A console provider
// writing from its own background thread is a second party on that lock, and the two can deadlock:
// the handler's exception is never reported, and the invocation hangs until the function times out
// rather than failing fast. This provider writes through Amazon.Lambda.Core's LambdaLogger, which
// is the single-lock path, and it keeps what the console provider loses on the way - the request id
// on every line.
//
// Deploy the function with its log format set to JSON. Each entry is then one JSON record, and the
// values in its message are fields of their own. A local run under the emulator above logs the same
// way. IncludeException is for a function left on Lambda's text format, where this provider leaves
// a logged exception out of the line unless told otherwise.
services.AddLogging(builder =>
    builder
        .AddLambdaLogger(new LambdaLoggerOptions { IncludeException = true })
        .SetMinimumLevel(LogLevel.Information)
);

// What the framework reads configuration and the environment through, and what decides each
// [IfEnvironment] and [IfNotEnvironment] registration. AddHardenedEnvironment registers it as both,
// and it has to come before PopulateServiceCollection.
services.AddHardenedEnvironment(environment);

new Application().PopulateServiceCollection(services);

// The container is built before the loop starts, on purpose: a missing registration is then a cold
// start that fails immediately with the name of what was missing, rather than the first invocation
// of the day failing while every later one on a warm sandbox succeeds. In development it also
// refuses a singleton that takes a scoped service.
await HardenedLambdaBootstrap.Run(services.BuildHardenedServiceProvider());
#endif
#if (gcp)
using Hardened.Gcp.CloudRun.Runtime.Hosting;
using Hardened.Shared.Runtime.Application;
using Hardened.Web.Kestrel.Runtime;
using Hardened1;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// The whole of the entry point, and the Cloud Run container contract: listen on PORT, drain on
// SIGTERM. Nothing here names the trigger: the handler's attribute decided which adapter got
// registered, and the front door that adapter teaches runs ahead of routing on this socket.

// Registered by the application, not the framework: only the application knows where its
// environment name and arguments come from. HARDENED_ENVIRONMENT names it, then DOTNET_ENVIRONMENT
// and ASPNETCORE_ENVIRONMENT. With none of them set it is "production". The launch profile sets
// HARDENED_ENVIRONMENT=development for a local run.
var environment = new EnvironmentImpl(arguments: args);

var services = new ServiceCollection();

services.AddLogging(builder => builder.AddSimpleConsole(options => options.SingleLine = true));

// What the framework reads configuration and the environment through, and what decides each
// [IfEnvironment] and [IfNotEnvironment] registration. AddHardenedEnvironment registers it as both,
// and it has to come before PopulateServiceCollection.
services.AddHardenedEnvironment(environment);

new Application().PopulateServiceCollection(services);

// Every interface on the port Cloud Run names in PORT, 8080 when it is unset - which is what a
// container started by hand sees, so `dotnet run` answers on 8080 too.
await using var app = HardenedKestrelApplication.Create(services, CloudRunHost.Listen);

await app.StartAsync();

Console.WriteLine($"Listening on {string.Join(", ", app.Addresses)}");

// SIGTERM is how Cloud Run retires an instance, ten seconds before SIGKILL. This waits for it and
// gives what is in flight those ten seconds.
await CloudRunHost.RunAsync(app);
#endif
#if (azure)
using Hardened.Azure.Functions.Runtime.Hosting;
using Hardened.Shared.Runtime.Application;
using Hardened1;
using Microsoft.Extensions.Hosting;

// The whole of the entry point: the isolated worker the Functions host starts, speaking gRPC back
// to it. Nothing here names the trigger: the handler's attribute decided which adapter got
// registered and which function the generator wrote for the host to index. The same process runs
// under `func start` and in Azure, so there is no local branch.
//
// ConfigureFunctionsWorkerDefaults and not ConfigureFunctionsWebApplication: nothing here starts
// an ASP.NET Core server, and a request reaches the worker over the worker channel.
//
// The factory validates scopes as the container is built when the environment is development, as
// every other host does.

// HARDENED_ENVIRONMENT names the environment, and local.settings.json sets it to development for
// `func start`. UseHardened registers it with AddHardenedEnvironment before the application's
// services.
var environment = new EnvironmentImpl(arguments: args);

var host = new HostBuilder()
    .UseServiceProviderFactory(new HardenedServiceProviderFactory())
    .ConfigureFunctionsWorkerDefaults(worker => worker.UseHardened<Application>(environment))
    .Build();

host.Run();
#endif
