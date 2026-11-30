using System.Runtime.CompilerServices;

namespace Hardened.Shared.Testing.Tests.Infrastructure;

/// <summary>
/// The exact-type check that also hands back the value.
/// </summary>
/// <remarks>
/// <c>Is&lt;T&gt;</c> returns the value and passes for a type derived from <c>T</c>, and comparing
/// <c>GetType()</c> with <c>typeof(T)</c> is exact and returns nothing. The tests here named the
/// exact type and then used the value, which takes both.
/// </remarks>
internal static class ExactTypeSyntax
{
    public static T IsExactly<T>(
        object? value,
        [CallerArgumentExpression(nameof(value))] string? expression = null
    )
    {
        Verify(
            value?.GetType() == typeof(T),
            $"expected {expression} to be exactly {typeof(T)}, was {value?.GetType().ToString() ?? "null"}"
        );

        return (T)value!;
    }
}
