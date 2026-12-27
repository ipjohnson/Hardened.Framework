using DependencyModules.Runtime.Attributes;
using Hardened.Web.Runtime.Attributes;

namespace Hardened.IntegrationTests.WebApp.SUT.Controllers;

/// <summary>
/// A handler whose constructor asks for a service the container cannot construct.
/// </summary>
/// <remarks>
/// <para>
/// H-13 from the 0.19.0-rc1000 trial. The handler is constructed at
/// <c>FilterOrder.HandlerCreation</c>, ahead of the filter that writes a response, and the
/// container's exception unwound past it, so this answered a 500 with <c>Content-Length: 0</c>.
/// </para>
/// <para>
/// The service is registered and its constructor throws. An unregistered one would fail the
/// container at build, because every test container validates its registrations.
/// </para>
/// </remarks>
public class UnsatisfiableController
{
    public UnsatisfiableController(IUnconstructibleService service)
    {
        _ = service;
    }

    [Get("/errors/unsatisfiable")]
    public string Get() => "unreachable";
}

public interface IUnconstructibleService;

[TransientService]
public class UnconstructibleService : IUnconstructibleService
{
    public UnconstructibleService() =>
        throw new InvalidOperationException("This service cannot be constructed.");
}
