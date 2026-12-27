namespace Hardened.Requests.Abstract.Errors;

/// <summary>
/// States the body an <see cref="IExceptionToModelConverter"/> sends at a status, so the published
/// document describes it.
///
/// <code>
/// [ConvertsTo&lt;ValidationProblem&gt;(400)]
/// [SingletonService(Using = RegistrationType.Replace)]
/// public class ValidationProblemConverter : IExceptionToModelConverter { }
/// </code>
/// </summary>
/// <remarks>
/// <para>
/// The build reads it off a converter class in the application's own project. At the declared
/// status, the document describes <typeparamref name="TModel"/> wherever it would otherwise list
/// the framework's <c>RequestValidationError</c> or <c>ErrorModel</c>: the validation 400, the
/// 415, 401, 403 and timeout refusals, and a status a filter declares with
/// <c>[AnswersStatus]</c>. A body the operation itself declares at that status is left as it is.
/// </para>
/// <para>
/// Nothing reads it at run time. The converter decides the body, and this states what it decided.
/// </para>
/// </remarks>
/// <typeparam name="TModel">The body the converter returns at <see cref="Status"/>.</typeparam>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class ConvertsToAttribute<TModel> : Attribute
{
    /// <param name="status">The status the converter answers with <typeparamref name="TModel"/>.</param>
    public ConvertsToAttribute(int status)
    {
        Status = status;
    }

    /// <summary>The status the converter answers with <typeparamref name="TModel"/>.</summary>
    public int Status { get; }

    /// <summary>
    /// The media type a JSON serializer sends the body under: <c>application/json</c> or
    /// <c>application/problem+json</c>.
    /// </summary>
    /// <remarks>
    /// Null means <c>application/problem+json</c> when <typeparamref name="TModel"/> implements
    /// <c>IProblemDetails</c> and <c>application/json</c> otherwise, which is what the JSON
    /// serializers do. Set <c>application/problem+json</c> for another model only when the converter
    /// commits <c>context.Response.ContentType</c> to it.
    /// </remarks>
    public string? ContentType { get; set; }
}
