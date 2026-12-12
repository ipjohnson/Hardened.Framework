using Hardened.Shared.Runtime.Application;
using Xunit;

namespace Hardened.Shared.Runtime.Tests.Application;

/// <summary>
/// The two places <see cref="EnvironmentImpl"/> reaches past its dictionary into the host: the
/// <c>HARDENED_ENVIRONMENT</c> variable that names an unnamed environment, and the fallback read in
/// <c>Value&lt;T&gt;</c>.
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
    /// Documented default: with no name and no variable, the environment is <c>development</c> —
    /// the safe end of the range to default to.
    /// </summary>
    [VerifyTest]
    [EnvVar("HARDENED_ENVIRONMENT", null)]
    public void TheDefaultEnvironmentIsDevelopment()
    {
        Assert.Equal("development", new EnvironmentImpl().Name);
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
