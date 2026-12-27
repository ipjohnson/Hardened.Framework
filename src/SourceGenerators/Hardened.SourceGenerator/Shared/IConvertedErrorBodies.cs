namespace Hardened.SourceGenerator.Shared;

/// <summary>
/// The bodies a replacement <c>IExceptionToModelConverter</c> declares with <c>[ConvertsTo&lt;T&gt;]</c>,
/// for the generator writing the document.
/// </summary>
/// <remarks>
/// An interface for the reason <see cref="IEntryPointFilterFacts"/> is one: <c>Shared</c> cannot
/// name the response models. <c>ConvertedErrorBodies</c> is the implementation and the only one.
/// </remarks>
public interface IConvertedErrorBodies
{
    /// <summary>Whether any declaration was read.</summary>
    bool IsEmpty { get; }
}
