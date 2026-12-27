namespace Hardened.IntegrationTests.Web.SUT;

/// <summary>
/// An enum a library declares with no <c>[JsonEnumNaming]</c> anywhere in the library. An
/// application that serves it writes it under the application's naming.
/// </summary>
public enum Shade
{
    Light,
    DarkGrey,
}

/// <summary>
/// A model shared from this library and served by <c>Hardened.IntegrationTests.WebApp.SUT</c>.
/// </summary>
public record Paint(string Name, Shade Shade);
