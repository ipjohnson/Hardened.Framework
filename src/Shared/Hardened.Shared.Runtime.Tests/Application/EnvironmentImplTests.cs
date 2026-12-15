using DependencyModules.Runtime.Interfaces;
using Hardened.Shared.Runtime.Application;
using Xunit;

namespace Hardened.Shared.Runtime.Tests.Application;

/// <summary>
/// <see cref="EnvironmentImpl"/> driven entirely through its dictionary seam.
///
/// <para>
/// Every environment here is given an explicit name and explicit values, so nothing in this class
/// reads or writes the host's environment. The tests that must touch the process environment live
/// in <see cref="ProcessEnvironmentTests"/>, which owns that global on its own.
/// </para>
/// </summary>
public class EnvironmentImplTests
{
    private static EnvironmentImpl Environment(params (string Name, string Value)[] values) =>
        new(
            name: "test",
            environmentValues: values.ToDictionary(pair => pair.Name, pair => pair.Value)
        );

    [VerifyTest]
    public void AnExplicitNameIsTheEnvironmentName()
    {
        Assert.Equal("staging", new EnvironmentImpl("staging").Name);
    }

    [VerifyTest]
    public void ArgumentsDefaultToNoneRatherThanNull()
    {
        Assert.Empty(new EnvironmentImpl("test").Arguments);
    }

    [VerifyTest]
    public void ArgumentsAreKeptInTheOrderTheyWereGiven()
    {
        var environment = new EnvironmentImpl("test", arguments: ["--first", "--second"]);

        Assert.Equal(["--first", "--second"], environment.Arguments);
    }

    [VerifyTest]
    public void AValueInTheDictionaryIsReturned()
    {
        Assert.Equal(
            "http://localhost",
            Environment(("SERVICE_URL", "http://localhost")).Value<string>("SERVICE_URL")
        );
    }

    /// <summary>
    /// The default is returned rather than null, for a key nothing supplied. This is the branch the
    /// generated configuration read depends on: it passes the field's current value as the default.
    /// </summary>
    [VerifyTest]
    public void AMissingValueFallsBackToTheDefault()
    {
        Assert.Equal("fallback", Environment().Value("SERVICE_URL", "fallback"));
    }

    [VerifyTest]
    public void AMissingValueWithNoDefaultIsNull()
    {
        Assert.Null(Environment().Value<string>("SERVICE_URL"));
    }

    /// <summary>
    /// An environment constructed with no dictionary at all takes a different path from one
    /// constructed with an empty dictionary — the null-conditional lookup is skipped entirely.
    /// </summary>
    [VerifyTest]
    public void AnEnvironmentWithNoDictionaryFallsBackToTheDefault()
    {
        Assert.Equal("fallback", new EnvironmentImpl("test").Value("SERVICE_URL", "fallback"));
    }

    /// <summary>
    /// An empty value is treated as absent, not as an empty string. A deployment that sets a
    /// variable to nothing gets the default rather than "".
    /// </summary>
    [VerifyTest]
    public void AnEmptyValueIsTreatedAsAbsent()
    {
        Assert.Equal("fallback", Environment(("SERVICE_URL", "")).Value("SERVICE_URL", "fallback"));
    }

    [VerifyTest]
    [Row("90", 90)]
    [Row("0", 0)]
    [Row("-1", -1)]
    public void AnIntegerValueIsConverted(string raw, int expected)
    {
        Assert.Equal(expected, Environment(("RETENTION_DAYS", raw)).Value<int>("RETENTION_DAYS"));
    }

    [VerifyTest]
    [Row("true", true)]
    [Row("True", true)]
    [Row("false", false)]
    public void ABooleanValueIsConverted(string raw, bool expected)
    {
        Assert.Equal(expected, Environment(("VERBOSE", raw)).Value<bool>("VERBOSE"));
    }

    [VerifyTest]
    public void ADoubleValueIsConverted()
    {
        Assert.Equal(1.5, Environment(("RATIO", "1.5")).Value<double>("RATIO"));
    }

    [VerifyTest]
    public void ALongValueIsConverted()
    {
        Assert.Equal(9_000_000_000L, Environment(("SIZE", "9000000000")).Value<long>("SIZE"));
    }

    /// <summary>
    /// A string is returned without going through <c>Convert.ChangeType</c> at all, which is a
    /// separate branch and the one taken by almost every real read.
    /// </summary>
    [VerifyTest]
    public void AStringValueIsReturnedWithoutConversion()
    {
        Assert.Equal(
            "not-a-number",
            Environment(("SERVICE_URL", "not-a-number")).Value<string>("SERVICE_URL")
        );
    }

    /// <summary>
    /// A configuration model is built when a handler first resolves it, so this surfaces in a log
    /// line about the handler. The variable's name is what an operator needs to fix it.
    /// </summary>
    [VerifyTest]
    public void AValueThatCannotBeConvertedThrowsNamingTheVariable()
    {
        var exception = Assert.Throws<FormatException>(() =>
            Environment(("RETENTION_DAYS", "ninety")).Value<int>("RETENTION_DAYS")
        );

        Assert.StartsWith(
            "The environment variable RETENTION_DAYS could not be read as Int32: ",
            exception.Message
        );
        Assert.IsType<FormatException>(exception.InnerException);
        Assert.EndsWith(exception.InnerException.Message, exception.Message);
    }

    [VerifyTest]
    public void ANumberOutOfRangeThrowsNamingTheVariable()
    {
        var exception = Assert.Throws<OverflowException>(() =>
            Environment(("RETENTION_DAYS", "9000000000")).Value<int>("RETENTION_DAYS")
        );

        Assert.StartsWith(
            "The environment variable RETENTION_DAYS could not be read as Int32: ",
            exception.Message
        );
    }

    /// <summary>
    /// <c>Convert.ChangeType</c> converts text to no enum, and says so with an
    /// <see cref="InvalidCastException"/> whether the value is right or wrong.
    /// </summary>
    [VerifyTest]
    public void ATypeTextDoesNotConvertToThrowsNamingTheVariable()
    {
        var exception = Assert.Throws<InvalidCastException>(() =>
            Environment(("REPORT_DAY", "Monday")).Value<DayOfWeek>("REPORT_DAY")
        );

        Assert.StartsWith(
            "The environment variable REPORT_DAY could not be read as DayOfWeek: ",
            exception.Message
        );
    }

    /// <summary>
    /// <c>Convert.ChangeType</c> refuses a nullable type, so a nullable field read from a variable
    /// threw whenever the variable was set.
    /// </summary>
    [VerifyTest]
    public void ANullableTypeIsReadAsItsUnderlyingType()
    {
        var environment = Environment(("PAGE_SIZE", "25"));

        Assert.Equal(25, environment.Value<int?>("PAGE_SIZE"));
        Assert.Null(environment.Value<int?>("UNSET"));
    }

    /// <summary>
    /// With the process's culture, <c>de-DE</c> read <c>1.5</c> as <c>15</c>, because a period
    /// separates thousands there. Route, query and header values are read with the invariant
    /// culture, and a variable is written for a machine in the same way.
    /// </summary>
    [VerifyTest]
    public void ANumberIsReadWithTheInvariantCulture()
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;

        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(
                "de-DE"
            );

            Assert.Equal(1.5, Environment(("RATIO", "1.5")).Value<double>("RATIO"));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }

    [VerifyTest]
    public void CustomDataIsReturnedWhenPresent()
    {
        var environment = new EnvironmentImpl(
            "test",
            customData: new Dictionary<string, object> { ["handler"] = 42 }
        );

        Assert.Equal(42, environment.CustomData<int>("handler"));
    }

    [VerifyTest]
    public void MissingCustomDataFallsBackToTheDefault()
    {
        var environment = new EnvironmentImpl(
            "test",
            customData: new Dictionary<string, object> { ["handler"] = 42 }
        );

        Assert.Equal(-1, environment.CustomData("absent", -1));
    }

    /// <summary>
    /// No custom data dictionary at all is the common case, and takes a different branch from a
    /// dictionary that simply does not hold the key.
    /// </summary>
    [VerifyTest]
    public void CustomDataWithNoDictionaryFallsBackToTheDefault()
    {
        Assert.Equal(-1, new EnvironmentImpl("test").CustomData("handler", -1));
    }

    [VerifyTest]
    public void CustomDataOfTheWrongTypeThrowsRatherThanReturningTheDefault()
    {
        var environment = new EnvironmentImpl(
            "test",
            customData: new Dictionary<string, object> { ["handler"] = "a string" }
        );

        Assert.Throws<InvalidCastException>(() => environment.CustomData<int>("handler"));
    }

    /// <summary>
    /// <c>IModuleEnvironment</c> is what DependencyModules registers against, and
    /// <see cref="IHardenedEnvironment"/> satisfies it with default interface implementations. If
    /// they stopped forwarding, environment-scoped service registration would silently see the wrong
    /// environment.
    /// </summary>
    [VerifyTest]
    public void TheModuleEnvironmentNameIsTheHardenedEnvironmentName()
    {
        IModuleEnvironment environment = new EnvironmentImpl("staging");

        Assert.Equal("staging", environment.EnvironmentName);
    }

    [VerifyTest]
    public void TheModuleEnvironmentValueIsTheHardenedEnvironmentValue()
    {
        IModuleEnvironment environment = Environment(("SERVICE_URL", "http://localhost"));

        Assert.Equal("http://localhost", environment.Value("SERVICE_URL"));
    }

    [VerifyTest]
    public void TheModuleEnvironmentValueIsNullForAnUnsetVariable()
    {
        IModuleEnvironment environment = Environment();

        Assert.Null(environment.Value("SERVICE_URL"));
    }
}

/// <summary>
/// <c>Matches</c> and <c>MatchesVariable</c> — how a module asks "am I in production?" without
/// string-comparing the name itself everywhere.
/// </summary>
public class EnvironmentMatchingTests
{
    [VerifyTest]
    [Row("production", "production", true)]
    [Row("production", "Production", true)]
    [Row("Production", "production", true)]
    [Row("PRODUCTION", "production", true)]
    [Row("production", "development", false)]
    [Row("prod", "production", false)]
    public void MatchesComparesTheEnvironmentNameWithoutCase(
        string name,
        string candidate,
        bool expected
    )
    {
        Assert.Equal(expected, new EnvironmentImpl(name).Matches(candidate));
    }

    [VerifyTest]
    public void MatchesIsTrueWhenAnyCandidateMatches()
    {
        Assert.True(new EnvironmentImpl("staging").Matches("production", "staging"));
    }

    [VerifyTest]
    public void MatchesIsFalseWhenNoCandidateMatches()
    {
        Assert.False(new EnvironmentImpl("staging").Matches("production", "development"));
    }

    /// <summary>Asking whether the environment is one of nothing is false, not an error.</summary>
    [VerifyTest]
    public void MatchesWithNoCandidatesIsFalse()
    {
        Assert.False(new EnvironmentImpl("staging").Matches());
    }

    [VerifyTest]
    [Row("on", "on", true)]
    [Row("ON", "on", true)]
    [Row("on", "ON", true)]
    [Row("on", "off", false)]
    public void MatchesVariableComparesTheValueWithoutCase(
        string actual,
        string expected,
        bool matches
    )
    {
        var environment = new EnvironmentImpl(
            "test",
            environmentValues: new Dictionary<string, string> { ["FEATURE"] = actual }
        );

        Assert.Equal(matches, environment.MatchesVariable("FEATURE", expected));
    }

    /// <summary>
    /// An unset variable reads as the empty string rather than null, so <c>MatchesVariable</c>
    /// answers false instead of throwing. A feature flag nobody set is off.
    /// </summary>
    [VerifyTest]
    public void MatchesVariableIsFalseForAnUnsetVariable()
    {
        Assert.False(new EnvironmentImpl("test").MatchesVariable("FEATURE", "on"));
    }

    [VerifyTest]
    public void MatchesVariableIsTrueWhenTheExpectedValueIsAlsoEmpty()
    {
        Assert.True(new EnvironmentImpl("test").MatchesVariable("FEATURE", ""));
    }

    /// <summary>
    /// A process that names no environment is production, wherever it runs. It was development
    /// everywhere but Lambda, and served <c>/docs</c>. Read through a delegate, because setting the
    /// process's own variables would race every other test that builds an environment.
    /// </summary>
    [VerifyTest]
    [Row(null)]
    [Row("")]
    public void AProcessThatNamesNoEnvironmentDefaultsToProduction(string? value)
    {
        Assert.Equal("production", EnvironmentImpl.DefaultName(_ => value));
    }

    /// <summary>
    /// The Lambda service's variable no longer decides anything. A function it started is
    /// production because nothing named another environment.
    /// </summary>
    [VerifyTest]
    public void TheLambdaRuntimeVariableDoesNotNameTheEnvironment()
    {
        Assert.Equal(
            "production",
            EnvironmentImpl.DefaultName(name =>
                name == "AWS_LAMBDA_RUNTIME_API" ? "127.0.0.1:9001" : null
            )
        );
    }

    /// <summary>
    /// A deployment configured the .NET way names its environment through either variable, in
    /// .NET's own capitalisation, and gets the lower-case name the rest of Hardened compares.
    /// </summary>
    [VerifyTest]
    [Row("DOTNET_ENVIRONMENT", "Production", "production")]
    [Row("DOTNET_ENVIRONMENT", "Development", "development")]
    [Row("ASPNETCORE_ENVIRONMENT", "Production", "production")]
    [Row("ASPNETCORE_ENVIRONMENT", "Development", "development")]
    [Row("ASPNETCORE_ENVIRONMENT", "Staging", "staging")]
    public void ADotNetVariableNamesTheEnvironmentInLowerCase(
        string variable,
        string value,
        string expected
    )
    {
        Assert.Equal(
            expected,
            EnvironmentImpl.DefaultName(name => name == variable ? value : null)
        );
    }

    /// <summary>
    /// <c>DOTNET_ENVIRONMENT</c> is read before <c>ASPNETCORE_ENVIRONMENT</c>.
    /// </summary>
    [VerifyTest]
    public void DotNetEnvironmentIsReadBeforeAspNetCoreEnvironment()
    {
        var variables = new Dictionary<string, string>
        {
            ["DOTNET_ENVIRONMENT"] = "Staging",
            ["ASPNETCORE_ENVIRONMENT"] = "Development",
        };

        Assert.Equal(
            "staging",
            EnvironmentImpl.DefaultName(name => variables.GetValueOrDefault(name))
        );
    }

    /// <summary>
    /// An empty <c>DOTNET_ENVIRONMENT</c> is unset, so <c>ASPNETCORE_ENVIRONMENT</c> still names the
    /// environment rather than an empty name winning.
    /// </summary>
    [VerifyTest]
    public void AnEmptyDotNetEnvironmentFallsThroughToAspNetCoreEnvironment()
    {
        var variables = new Dictionary<string, string>
        {
            ["DOTNET_ENVIRONMENT"] = "",
            ["ASPNETCORE_ENVIRONMENT"] = "Development",
        };

        Assert.Equal(
            "development",
            EnvironmentImpl.DefaultName(name => variables.GetValueOrDefault(name))
        );
    }
}
