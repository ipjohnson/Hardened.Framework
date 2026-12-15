namespace Hardened.Shared.Runtime.Application;

public class EnvironmentImpl : IHardenedEnvironment
{
    private readonly IDictionary<string, string>? _environmentValues;
    private readonly IDictionary<string, object>? _customData;

    public EnvironmentImpl(
        string? name = null,
        IDictionary<string, string>? environmentValues = null,
        IReadOnlyList<string>? arguments = null,
        IDictionary<string, object>? customData = null
    )
    {
        Name =
            name
            ?? System.Environment.GetEnvironmentVariable("HARDENED_ENVIRONMENT")
            ?? DefaultName(System.Environment.GetEnvironmentVariable);
        _environmentValues = environmentValues;
        _customData = customData;
        Arguments = arguments ?? Array.Empty<string>();
    }

    public string Name { get; }

    /// <summary>
    /// The name an environment takes when neither the constructor nor <c>HARDENED_ENVIRONMENT</c>
    /// gives one: <c>DOTNET_ENVIRONMENT</c>, then <c>ASPNETCORE_ENVIRONMENT</c>, in lower case,
    /// and <c>production</c> when neither is set.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A host deployed without <c>HARDENED_ENVIRONMENT</c> ran as <c>development</c>, and served
    /// <c>/docs</c> and every <c>[IfEnvironment("development")]</c> registration, with nothing at
    /// startup to say so. A local run names <c>development</c> instead: each template's launch
    /// profile sets <c>HARDENED_ENVIRONMENT</c>, and so does its <c>local.settings.json</c> on
    /// Azure Functions.
    /// </para>
    /// <para>
    /// A name from the .NET variables is lower-cased because .NET spells its environments
    /// <c>Development</c> and <c>Production</c>, and <c>AppConfig.Amend</c> compares a name
    /// exactly. An empty .NET variable counts as unset.
    /// </para>
    /// </remarks>
    /// <param name="variable">Reads an environment variable, or answers null when it is unset.</param>
    public static string DefaultName(Func<string, string?> variable) =>
        DotNetName(variable("DOTNET_ENVIRONMENT"))
        ?? DotNetName(variable("ASPNETCORE_ENVIRONMENT"))
        ?? "production";

    private static string? DotNetName(string? value) =>
        string.IsNullOrEmpty(value) ? null : value.ToLowerInvariant();

    public IReadOnlyList<string> Arguments { get; }

    public T? Value<T>(string name, T? defaultValue = default)
    {
        string? envValue = null;

        _environmentValues?.TryGetValue(name, out envValue);

        if (string.IsNullOrEmpty(envValue))
        {
            envValue = Environment.GetEnvironmentVariable(name);
        }

        if (!string.IsNullOrEmpty(envValue))
        {
            return EnvironmentValue.Convert<T>(name, envValue);
        }

        return defaultValue;
    }

    public T? CustomData<T>(string name, T? defaultValue = default)
    {
        if (_customData != null && _customData.TryGetValue(name, out var value))
        {
            return (T)value;
        }

        return defaultValue;
    }
}
