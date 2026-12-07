using Hardened.Shared.Testing.Impl;

namespace Hardened.Shared.Testing.Tests.Impl;

/// <summary>
/// A test's environment reads the values a test declares with the conversion the application's
/// environment uses, so a test sees the failure a deployment would.
/// </summary>
public partial class TestEnvironmentTests
{
    private static TestEnvironment Environment(string name, object value) =>
        new("test", new Dictionary<string, object> { [name] = value });

    [VerifyTest]
    public void AValueOfTheTypeAskedForIsReturnedAsItIs()
    {
        Environment("RETENTION_DAYS", 90).Value<int>("RETENTION_DAYS").Should().Be(90);
    }

    [VerifyTest]
    public void TextIsConvertedToTheTypeAskedFor()
    {
        Environment("RETENTION_DAYS", "90").Value<int?>("RETENTION_DAYS").Should().Be(90);
    }

    [VerifyTest]
    public void AValueThatCannotBeConvertedThrowsNamingTheVariable()
    {
        var exception = ThrowsExactly<FormatException>(() =>
            Environment("FLEET_LOW_FUEL_PERCENT", "fifteen").Value<int>("FLEET_LOW_FUEL_PERCENT")
        );

        exception
            .Message.Should()
            .StartWith(
                "The environment variable FLEET_LOW_FUEL_PERCENT could not be read as Int32: "
            );
    }
}
