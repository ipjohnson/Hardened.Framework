using Hardened.Shared.Runtime.Application;
using Xunit;

namespace Hardened.Shared.Runtime.Tests.Application;

/// <summary>
/// The two places <see cref="EnvironmentImpl"/> reaches past its dictionary into the host: the
/// variables that name an unnamed environment, and the fallback read in <c>Value&lt;T&gt;</c>.
/// </summary>
/// <remarks>
/// Each test runs in its own process, started with the variable it names in <c>[EnvVar]</c>, so no
/// other test sees it. A null value starts the process without the variable.
/// </remarks>
[OwnProcess]
public class ProcessEnvironmentTests
{
    /// <summary>
    /// Documented behaviour: an environment given no name takes it from <c>HARDENED_ENVIRONMENT</c>.
    /// This is how a deployed process knows which environment it is in.
    /// </summary>
    [VerifyTest]
    [EnvVar("HARDENED_ENVIRONMENT", "production")]
    public void AnUnnamedEnvironmentTakesItsNameFromHardenedEnvironment()
    {
        Assert.Equal("production", new EnvironmentImpl().Name);
    }

    /// <summary>
    /// An explicit name wins. A test host that constructs its own environment must not be overridden
    /// by whatever the developer's shell happens to export.
    /// </summary>
    [VerifyTest]
    [EnvVar("HARDENED_ENVIRONMENT", "production")]
    public void AnExplicitNameWinsOverHardenedEnvironment()
    {
        Assert.Equal("staging", new EnvironmentImpl("staging").Name);
    }

    /// <summary>
    /// Documented default: with no name and no variable, the environment is <c>production</c>. A
    /// host deployed without naming an environment serves nothing gated on <c>development</c>.
    /// </summary>
    [VerifyTest]
    [EnvVar("HARDENED_ENVIRONMENT", null)]
    [EnvVar("DOTNET_ENVIRONMENT", null)]
    [EnvVar("ASPNETCORE_ENVIRONMENT", null)]
    public void TheDefaultEnvironmentIsProduction()
    {
        Assert.Equal("production", new EnvironmentImpl().Name);
    }

    /// <summary>
    /// With <c>HARDENED_ENVIRONMENT</c> unset, <c>DOTNET_ENVIRONMENT</c> names the environment,
    /// lower-cased.
    /// </summary>
    [VerifyTest]
    [EnvVar("HARDENED_ENVIRONMENT", null)]
    [EnvVar("DOTNET_ENVIRONMENT", "Development")]
    [EnvVar("ASPNETCORE_ENVIRONMENT", null)]
    public void DotNetEnvironmentNamesAnUnnamedEnvironment()
    {
        Assert.Equal("development", new EnvironmentImpl().Name);
    }

    /// <summary>
    /// With <c>HARDENED_ENVIRONMENT</c> and <c>DOTNET_ENVIRONMENT</c> unset,
    /// <c>ASPNETCORE_ENVIRONMENT</c> names the environment, lower-cased.
    /// </summary>
    [VerifyTest]
    [EnvVar("HARDENED_ENVIRONMENT", null)]
    [EnvVar("DOTNET_ENVIRONMENT", null)]
    [EnvVar("ASPNETCORE_ENVIRONMENT", "Production")]
    public void AspNetCoreEnvironmentNamesAnUnnamedEnvironment()
    {
        Assert.Equal("production", new EnvironmentImpl().Name);
    }

    /// <summary>
    /// <c>HARDENED_ENVIRONMENT</c> wins over both .NET variables, and keeps the case it is given.
    /// </summary>
    [VerifyTest]
    [EnvVar("HARDENED_ENVIRONMENT", "Staging")]
    [EnvVar("DOTNET_ENVIRONMENT", "Development")]
    [EnvVar("ASPNETCORE_ENVIRONMENT", "Development")]
    public void HardenedEnvironmentWinsOverTheDotNetVariables()
    {
        Assert.Equal("Staging", new EnvironmentImpl().Name);
    }

    /// <summary>
    /// A variable nothing put in the dictionary is read from the process, which is how a Lambda
    /// picks up the variables its function configuration sets.
    /// </summary>
    [VerifyTest]
    [EnvVar("HARDENED_TEST_SERVICE_URL", "http://from-process")]
    public void AVariableNotInTheDictionaryIsReadFromTheProcess()
    {
        Assert.Equal(
            "http://from-process",
            new EnvironmentImpl("test").Value<string>("HARDENED_TEST_SERVICE_URL")
        );
    }

    /// <summary>
    /// The dictionary wins over the process. A test host seeding an environment must not be
    /// silently overridden by a variable the developer exported.
    /// </summary>
    [VerifyTest]
    [EnvVar("HARDENED_TEST_SERVICE_URL", "http://from-process")]
    public void ADictionaryValueWinsOverTheProcessVariable()
    {
        var environment = new EnvironmentImpl(
            "test",
            environmentValues: new Dictionary<string, string>
            {
                ["HARDENED_TEST_SERVICE_URL"] = "http://from-dictionary",
            }
        );

        Assert.Equal(
            "http://from-dictionary",
            environment.Value<string>("HARDENED_TEST_SERVICE_URL")
        );
    }

    /// <summary>
    /// An empty dictionary entry is not a value, so the process variable is consulted rather than
    /// the empty string being taken as an answer.
    /// </summary>
    [VerifyTest]
    [EnvVar("HARDENED_TEST_SERVICE_URL", "http://from-process")]
    public void AnEmptyDictionaryValueFallsThroughToTheProcessVariable()
    {
        var environment = new EnvironmentImpl(
            "test",
            environmentValues: new Dictionary<string, string> { ["HARDENED_TEST_SERVICE_URL"] = "" }
        );

        Assert.Equal("http://from-process", environment.Value<string>("HARDENED_TEST_SERVICE_URL"));
    }

    /// <summary>A value read from the process is converted like any other.</summary>
    [VerifyTest]
    [EnvVar("HARDENED_TEST_RETENTION_DAYS", "90")]
    public void AProcessVariableIsConvertedToTheRequestedType()
    {
        Assert.Equal(90, new EnvironmentImpl("test").Value<int>("HARDENED_TEST_RETENTION_DAYS"));
    }

    /// <summary>
    /// With neither a dictionary entry nor a process variable, the default is returned — the case
    /// every optional setting takes.
    /// </summary>
    [VerifyTest]
    [EnvVar("HARDENED_TEST_SERVICE_URL", null)]
    public void AVariableSetNowhereFallsBackToTheDefault()
    {
        Assert.Equal(
            "fallback",
            new EnvironmentImpl("test").Value("HARDENED_TEST_SERVICE_URL", "fallback")
        );
    }
}
