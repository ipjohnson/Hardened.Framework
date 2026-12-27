using Hardened.Web.Runtime.Responses;

namespace Hardened.IntegrationTests.OpenApi.ResponseModel.SUT.Tests;

/// <summary>
/// A contract that declares its own body at the validation status gets every field error in it.
/// </summary>
/// <remarks>
/// Arm B of the 0.42 trial declared a <c>Problem</c> at 400 and was answered
/// <c>{"title":"Bad Request","status":400}</c> for a request with three bad fields. Each request
/// here fails <c>minLength</c> on <c>name</c>, <c>pattern</c> on <c>code</c> and <c>minimum</c> on
/// <c>copies</c>.
/// </remarks>
public class DeclaredValidationBodyTests
{
    private const string ThreeInvalidFields = """{"name":"","code":"abc","copies":0}""";

    private static readonly string[] Fields = ["body.code", "body.copies", "body.name"];

    /// <summary>ASP.NET Core's shape: a map from each field to its messages.</summary>
    [VerifyTest]
    public async Task AnErrorsMapHoldsEachField(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Post(
            ThreeInvalidFields,
            "/labels/sheets",
            request => request.Headers["Content-Type"] = "application/json"
        );

        Assert.Equal(400, response.StatusCode);

        var problem = response.Deserialize<MapProblem>()!;

        Assert.Equal(400, problem.Status);
        Assert.Equal(ProblemTypes.BadRequest, problem.Type);

        var errors = problem.Errors!;

        Assert.Equal(Fields, errors.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.All(errors.Values, messages => Assert.NotEmpty(messages));
    }

    [VerifyTest]
    public async Task AnErrorsArrayHoldsEachField(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Post(
            ThreeInvalidFields,
            "/labels/batches",
            request => request.Headers["Content-Type"] = "application/json"
        );

        Assert.Equal(400, response.StatusCode);

        var problem = response.Deserialize<ArrayProblem>()!;

        Assert.Equal(400, problem.Status);

        var errors = problem.Errors!;

        Assert.Equal(
            Fields,
            errors.Select(error => error.Field).Order(StringComparer.Ordinal).ToArray()
        );
        Assert.All(errors, error => Assert.False(string.IsNullOrEmpty(error.Message)));
    }

    /// <summary>
    /// A body read off a malformed member is a validation failure too, and reaches the same body.
    /// </summary>
    [VerifyTest]
    public async Task AMemberOfTheWrongTypeIsAFieldError(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Post(
            """{"name":"aisle four","code":"ABC","copies":"many"}""",
            "/labels/batches",
            request => request.Headers["Content-Type"] = "application/json"
        );

        Assert.Equal(400, response.StatusCode);

        var error = Assert.Single(response.Deserialize<ArrayProblem>()!.Errors!);

        Assert.Equal("body.copies", error.Field);
    }

    [VerifyTest]
    public async Task AValidRequestStillAnswersItsSuccess(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Post(
            """{"name":"aisle four","code":"ABC","copies":2}""",
            "/labels/sheets",
            request => request.Headers["Content-Type"] = "application/json"
        );

        Assert.Equal(200, response.StatusCode);
    }

    private record MapProblem(
        string? Type,
        string? Title,
        int? Status,
        string? Detail,
        Dictionary<string, string[]>? Errors
    );

    private record ArrayProblem(string? Title, int? Status, List<FieldEntry>? Errors);

    private record FieldEntry(string? Field, string? Message);
}
