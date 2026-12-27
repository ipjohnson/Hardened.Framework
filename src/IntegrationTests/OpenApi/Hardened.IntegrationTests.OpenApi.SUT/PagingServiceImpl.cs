using Hardened.IntegrationTests.OpenApi.SUT.Models;
using Hardened.IntegrationTests.OpenApi.SUT.Services;
using Hardened.Requests.Abstract.Attributes;

namespace Hardened.IntegrationTests.OpenApi.SUT;

/// <summary>
/// Implements the interface <c>paging.yaml</c> generates. Each parameter is <c>int</c>, because
/// the contract's default is what an absent value binds to.
/// </summary>
[Handler]
public class PagingServiceImpl : IPagingService
{
    public Task<TicketPage> ListTickets(int pageSize) => Task.FromResult(new TicketPage(pageSize));

    public Task<TicketPage> ListArchivedTickets(int pageSize) =>
        Task.FromResult(new TicketPage(pageSize));
}
