using Hardened.Aws.Lambda.Http;
using Hardened.Aws.Lambda.Runtime.Tests.Infrastructure;
using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Testing;
using Hardened.Web.Runtime.Links;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Hardened.Aws.Lambda.Runtime.Tests.Adapters;

/// <summary>
/// The stage a client's URL carried, put back in front of the links built for that request.
/// </summary>
public class StageLinkTests
{
    private const string ExecuteApi = "abcdefgh.execute-api.us-east-1.amazonaws.com";

    private const string CustomDomain = "api.example.com";

    /// <summary>
    /// What each front door's event says the client's URL had in front of the routed path.
    /// </summary>
    [VerifyTest]
    [Row("HTTP API 2.0", ExecuteApi, "prod", "/prod")]
    [Row("HTTP API 2.0", ExecuteApi, "$default", null)]
    [Row("HTTP API 2.0", CustomDomain, "prod", null)]
    [Row("HTTP API 1.0", ExecuteApi, "prod", "/prod")]
    [Row("HTTP API 1.0", ExecuteApi, "$default", null)]
    [Row("HTTP API 1.0", CustomDomain, "prod", null)]
    [Row("REST API", ExecuteApi, "prod", "/prod")]
    [Row("REST API", CustomDomain, "prod", null)]
    [Row("function URL", "abcdefgh.lambda-url.us-east-1.on.aws", "$default", null)]
    [Row("load balancer", null, null, null)]
    public void TheStageIsWhatTheClientsUrlCarried(
        string frontDoor,
        string? domainName,
        string? stage,
        string? expected
    )
    {
        var request = Request(Event(frontDoor, domainName, stage, "/orders"));

        var stagePath = request switch
        {
            LambdaHttpRequest http => http.StagePath,
            LambdaProxyRequest proxy => proxy.StagePath,
            _ => throw new InvalidOperationException(request.GetType().Name),
        };

        Assert.Equal(expected, stagePath);
    }

    /// <summary>
    /// A stage name that only begins the first segment was not removed, so it is not put back.
    /// </summary>
    [VerifyTest]
    public void AStageThatIsOnlyAPrefixOfTheFirstSegmentIsNotTheStage()
    {
        var request = (LambdaHttpRequest)Request(FormatTwo(ExecuteApi, "todo", "/todos/1"));

        Assert.Equal("/todos/1", request.Path);
        Assert.Null(request.StagePath);
    }

    /// <summary>
    /// A clone is the same request from the same caller, so it carries the same stage.
    /// </summary>
    [VerifyTest]
    [Row("HTTP API 2.0")]
    [Row("REST API")]
    public void ACloneKeepsTheStage(string frontDoor)
    {
        var clone = Request(Event(frontDoor, ExecuteApi, "prod", "/orders"))
            .Clone(path: "/elsewhere");

        var stagePath = clone switch
        {
            LambdaHttpRequest http => http.StagePath,
            LambdaProxyRequest proxy => proxy.StagePath,
            _ => throw new InvalidOperationException(clone.GetType().Name),
        };

        Assert.Equal("/prod", stagePath);
    }

    /// <summary>
    /// The link a handler builds for the request, once the middleware has run.
    /// </summary>
    [VerifyTest]
    [Row("HTTP API 2.0", ExecuteApi, "prod", "", "/prod/orders/o-1")]
    [Row("HTTP API 2.0", ExecuteApi, "$default", "", "/orders/o-1")]
    [Row("HTTP API 2.0", CustomDomain, "prod", "", "/orders/o-1")]
    [Row("HTTP API 1.0", ExecuteApi, "prod", "", "/prod/orders/o-1")]
    [Row("REST API", ExecuteApi, "prod", "", "/prod/orders/o-1")]
    [Row("REST API", CustomDomain, "prod", "", "/orders/o-1")]
    [Row("HTTP API 2.0", ExecuteApi, "prod", "/v1/", "/v1/orders/o-1")]
    [Row("HTTP API 2.0", CustomDomain, "prod", "/v1", "/v1/orders/o-1")]
    public async Task ALinkCarriesTheStageUnlessABasePathIsConfigured(
        string frontDoor,
        string domainName,
        string stage,
        string basePath,
        string expected
    )
    {
        using var scope = Container(new LinkConfiguration { BasePath = basePath }).CreateScope();

        await RunMiddleware(scope.ServiceProvider, Event(frontDoor, domainName, stage, "/orders"));

        var links = scope.ServiceProvider.GetRequiredService<ILinkContext>();

        Assert.Equal(expected, links.Resolve("/orders/o-1"));
    }

    /// <summary>
    /// An absolute link puts the configured scheme and host in front of the stage.
    /// </summary>
    [VerifyTest]
    public async Task AnAbsoluteLinkCarriesTheStageAfterTheHost()
    {
        using var scope = Container(
                new LinkConfiguration { Scheme = "https", Host = "api.example.com" }
            )
            .CreateScope();

        await RunMiddleware(
            scope.ServiceProvider,
            Event("HTTP API 2.0", ExecuteApi, "prod", "/orders")
        );

        var links = scope.ServiceProvider.GetRequiredService<ILinkContext>();

        Assert.Equal("https://api.example.com/prod/orders/o-1", links.Absolute("/orders/o-1"));
    }

    /// <summary>
    /// The stage is the request's. A second request in its own scope does not see the first's.
    /// </summary>
    [VerifyTest]
    public async Task EachRequestHasItsOwnStage()
    {
        var container = Container(new LinkConfiguration());

        using var staged = container.CreateScope();
        using var unstaged = container.CreateScope();

        await RunMiddleware(
            staged.ServiceProvider,
            Event("HTTP API 2.0", ExecuteApi, "prod", "/orders")
        );
        await RunMiddleware(
            unstaged.ServiceProvider,
            Event("HTTP API 2.0", ExecuteApi, "$default", "/orders")
        );

        Assert.Equal(
            "/prod/orders",
            staged.ServiceProvider.GetRequiredService<ILinkContext>().Resolve("/orders")
        );
        Assert.Equal(
            "/orders",
            unstaged.ServiceProvider.GetRequiredService<ILinkContext>().Resolve("/orders")
        );
    }

    /// <summary>
    /// An application that registers its own link context keeps it.
    /// </summary>
    [VerifyTest]
    public async Task AnApplicationsOwnLinkContextWins()
    {
        var own = Substitute.For<ILinkContext>();

        var services = Services(new LinkConfiguration());

        services.AddSingleton(own);

        using var scope = services.BuildServiceProvider().CreateScope();

        await RunMiddleware(
            scope.ServiceProvider,
            Event("HTTP API 2.0", ExecuteApi, "prod", "/orders")
        );

        Assert.Same(own, scope.ServiceProvider.GetRequiredService<ILinkContext>());
    }

    /// <summary>
    /// The module's registration replaces the configured one whichever is registered first.
    /// </summary>
    [VerifyTest]
    [Row(true)]
    [Row(false)]
    public void TheModulesLinkContextReplacesTheConfiguredOne(bool webModuleFirst)
    {
        var services = new ServiceCollection();

        services.AddSingleton(Options.Create<ILinkConfiguration>(new LinkConfiguration()));

        if (webModuleFirst)
        {
            services.AddSingleton<ILinkContext, LinkContext>();
        }

        new LambdaHttpModule().ConfigureServices(services);

        if (!webModuleFirst)
        {
            // What [SingletonService(Using = RegistrationType.Try)] generates for LinkContext.
            services.TryAdd(ServiceDescriptor.Singleton<ILinkContext, LinkContext>());
        }

        using var scope = services.BuildServiceProvider().CreateScope();

        Assert.IsType<LambdaLinkContext>(scope.ServiceProvider.GetRequiredService<ILinkContext>());
    }

    private static ServiceCollection Services(LinkConfiguration configuration)
    {
        var services = new ServiceCollection();

        services.AddSingleton(Options.Create<ILinkConfiguration>(configuration));

        new LambdaHttpModule().ConfigureServices(services);

        return services;
    }

    private static ServiceProvider Container(LinkConfiguration configuration) =>
        Services(configuration).BuildServiceProvider();

    private static async Task RunMiddleware(IServiceProvider requestServices, string json)
    {
        var context = new TestExecutionContext(
            requestServices,
            requestServices,
            new StubKnownServices(),
            Request(json),
            new TestExecutionResponse(new MemoryStream()),
            VerificationGlue.Tests.TestContext.Current!.CancellationToken
        );

        var chain = Substitute.For<IExecutionChain>();

        chain.Context.Returns(context);

        await StageLinkMiddleware.Instance.Execute(chain);

        await chain.Received(1).Next();
    }

    private static IExecutionRequest Request(string json) =>
        new LambdaHttpAdapter().CreateRequest(Payloads.Payload(json), TestLambdaContext.Instance);

    /// <summary>
    /// The event each front door sends for a request to <paramref name="path"/>.
    /// </summary>
    /// <remarks>
    /// An HTTP API puts a named stage in front of the path on its <c>execute-api</c> host, and a
    /// custom domain's mapping sends the path without it. A REST API leaves the stage off
    /// <c>path</c> on every host.
    /// </remarks>
    private static string Event(string frontDoor, string? domainName, string? stage, string path)
    {
        var staged =
            domainName == ExecuteApi && stage is not null and not "$default"
                ? "/" + stage + path
                : path;

        return frontDoor switch
        {
            "HTTP API 2.0" or "function URL" => FormatTwo(domainName!, stage, staged),
            "HTTP API 1.0" => $$$"""
                {"version":"1.0","httpMethod":"GET","path":"{{{staged}}}",
                 "requestContext":{"domainName":"{{{domainName}}}","stage":"{{{stage}}}"}}
                """,
            "REST API" => $$$"""
                {"httpMethod":"GET","path":"{{{path}}}",
                 "requestContext":{"domainName":"{{{domainName}}}","stage":"{{{stage}}}",
                   "path":"{{{(domainName == ExecuteApi ? "/" + stage + path : path)}}}"}}
                """,
            "load balancer" => $$$"""
                {"requestContext":{"elb":{"targetGroupArn":"arn:aws:elasticloadbalancing:us-east-1:123:targetgroup/n/abc"}},
                 "httpMethod":"GET","path":"{{{path}}}","headers":{}}
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(frontDoor), frontDoor, null),
        };
    }

    private static string FormatTwo(string domainName, string? stage, string rawPath) =>
        $$$"""
            {"version":"2.0","rawPath":"{{{rawPath}}}",
             "requestContext":{"domainName":"{{{domainName}}}","stage":"{{{stage}}}",
               "http":{"method":"GET","path":"{{{rawPath}}}"}}
            }
            """;
}
