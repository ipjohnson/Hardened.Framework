using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Abstract.Middleware;
using Hardened.Shared.Runtime.Application;
using Microsoft.Extensions.DependencyInjection;

namespace Hardened.Aws.Lambda.Http;

/// <summary>
/// Gives the request's <see cref="LambdaLinkContext"/> the stage the client's URL carried.
/// </summary>
/// <remarks>
/// Middleware, so it runs before any handler or template can build a link. A request without a
/// named stage on the <c>execute-api</c> host resolves nothing.
/// </remarks>
internal sealed class StageLinkMiddleware : IExecutionFilter
{
    public static readonly StageLinkMiddleware Instance = new();

    public Task Execute(IExecutionChain chain)
    {
        var context = chain.Context;

        var stagePath = context.Request switch
        {
            LambdaHttpRequest request => request.StagePath,
            LambdaProxyRequest request => request.StagePath,
            _ => null,
        };

        if (
            stagePath != null
            && context.RequestServices?.GetService<LambdaLinkContext>() is { } links
        )
        {
            links.StagePath = stagePath;
        }

        return chain.Next();
    }
}

/// <summary>
/// Puts <see cref="StageLinkMiddleware"/> in the middleware chain.
/// </summary>
internal sealed class StageLinkStartupService : IStartupService
{
    public Task<bool> Startup(IServiceProvider rootProvider)
    {
        rootProvider
            .GetRequiredService<IMiddlewareService>()
            .Use(_ => StageLinkMiddleware.Instance);

        return Task.FromResult(true);
    }
}
