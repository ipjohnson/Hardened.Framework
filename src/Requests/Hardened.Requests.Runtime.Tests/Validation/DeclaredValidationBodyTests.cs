using System.Text.Json;
using Hardened.Requests.Runtime.Validation;
using Xunit;

namespace Hardened.Requests.Runtime.Tests.Validation;

/// <summary>
/// The members a contract's own validation body is filled with, one per shape an <c>errors</c>
/// member can have.
/// </summary>
public class DeclaredValidationBodyTests
{
    private static RequestValidationError Error(params (string Field, string Message)[] errors) =>
        new()
        {
            Errors = errors
                .Select(error => new RequestValidationFieldError
                {
                    Field = error.Field,
                    Code = "invalid",
                    Message = error.Message,
                })
                .ToList(),
        };

    [VerifyTest]
    public void TheSummaryNamesEachFieldWithItsMessage()
    {
        Assert.Equal(
            "body.name: name is required. body.copies: copies is too few.",
            DeclaredValidationBody.Summary(
                Error(("body.name", "name is required."), ("body.copies", "copies is too few."))
            )
        );
    }

    [VerifyTest]
    public void TheSummaryOfNoFieldErrorsIsTheDetail()
    {
        Assert.Equal(
            "One or more validation errors occurred.",
            DeclaredValidationBody.Summary(Error())
        );
    }

    [VerifyTest]
    public void EachLineIsOneFieldError()
    {
        Assert.Equal(
            ["body.name: name is required.", "body.code: code is malformed."],
            DeclaredValidationBody.Lines(
                Error(("body.name", "name is required."), ("body.code", "code is malformed."))
            )
        );
    }

    [VerifyTest]
    public void EachItemIsBuiltFromOneFieldError()
    {
        Assert.Equal(
            ["body.name", "body.code"],
            DeclaredValidationBody.Items(
                Error(("body.name", "name is required."), ("body.code", "code is malformed.")),
                error => error.Field
            )
        );
    }

    /// <summary>Two failures of one field share its entry.</summary>
    [VerifyTest]
    public void AMapOfStringsJoinsAFieldsMessages()
    {
        var messages = DeclaredValidationBody.MessagesByField(
            Error(("body.code", "code is too long."), ("body.code", "code is malformed."))
        );

        Assert.Equal("code is too long. code is malformed.", Assert.Single(messages).Value);
    }

    /// <summary>ASP.NET Core's <c>ValidationProblemDetails.errors</c>, as it reads on the wire.</summary>
    [VerifyTest]
    public void AMapOfArraysHoldsEachFieldsMessagesAsJson()
    {
        var messages = DeclaredValidationBody.MessageArraysByField(
            Error(
                ("body.code", "code is too long."),
                ("body.name", "name is required."),
                ("body.code", "code is malformed.")
            )
        );

        Assert.Equal(
            """{"body.code":["code is too long.","code is malformed."],"body.name":["name is required."]}""",
            JsonSerializer.Serialize(
                messages,
                DeclaredValidationBodyJson.Default.DictionaryStringJsonElement
            )
        );
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, JsonElement>))]
internal partial class DeclaredValidationBodyJson
    : System.Text.Json.Serialization.JsonSerializerContext;
