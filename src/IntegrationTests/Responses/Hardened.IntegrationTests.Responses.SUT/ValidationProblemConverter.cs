using DependencyModules.Runtime.Attributes;
using Hardened.Requests.Abstract.Errors;
using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Abstract.Responses;
using Hardened.Requests.Runtime.Errors;
using Hardened.Requests.Runtime.Validation;

namespace Hardened.IntegrationTests.Responses.SUT;

public record ValidationProblem(
    string Type,
    string Title,
    int Status,
    string? Detail,
    IReadOnlyList<RequestValidationFieldError> Errors
) : IProblemDetails;

/// <summary>
/// Replaces the body of every validation refusal in this application, and declares the body it
/// sends so the document describes it.
/// </summary>
[ConvertsTo<ValidationProblem>(400)]
[SingletonService(Using = RegistrationType.Replace)]
public class ValidationProblemConverter : IExceptionToModelConverter
{
    public const string ProblemType = "urn:responses:invalid-request";

    private readonly ExceptionToModelConverter _default = new();

    public (int, object) ConvertExceptionToModel(IExecutionContext context, Exception exp)
    {
        var (status, model) = _default.ConvertExceptionToModel(context, exp);

        if (model is RequestValidationError validation)
        {
            return (
                status,
                new ValidationProblem(
                    ProblemType,
                    "The request is invalid.",
                    status,
                    validation.Detail,
                    validation.Errors
                )
            );
        }

        return (status, model);
    }
}
