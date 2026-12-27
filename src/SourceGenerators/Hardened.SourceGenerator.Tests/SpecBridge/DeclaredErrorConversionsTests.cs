using System.Collections.Generic;
using System.Linq;
using Hardened.Generation.Models;
using Hardened.SourceGenerator.Requests;
using Xunit;

namespace Hardened.SourceGenerator.Tests.SpecBridge;

/// <summary>
/// How the framework's record, thrown, becomes the body a contract declares at its status: the
/// dictionary a described operation's handler info carries.
/// </summary>
/// <remarks>
/// The 0.41 trial's C-20: under throws mode, <c>throw new NotFound(...).AsException()</c> sent the
/// framework's problem document where the model declared <c>VanNotFound</c>. Asserted on the
/// model's expression here. The OpenAPI and Smithy fixtures compile it and throw through it.
/// </remarks>
public class DeclaredErrorConversionsTests
{
    private const string Dictionary =
        "new global::System.Collections.Generic.Dictionary<int, global::System.Func<object, object?>> { ";

    private static SchemaModel Van()
    {
        var schema = new SchemaModel { Name = "Van", Kind = SchemaKind.Object };

        schema.Properties.Add(
            new PropertyModel
            {
                Name = "vin",
                Type = "string",
                IsRequired = true,
            }
        );
        schema.Required.Add("vin");

        return schema;
    }

    private static SchemaModel Problem()
    {
        var schema = new SchemaModel { Name = "Problem", Kind = SchemaKind.Object };

        schema.Properties.Add(new PropertyModel { Name = "type", Type = "string" });
        schema.Properties.Add(new PropertyModel { Name = "title", Type = "string" });
        schema.Properties.Add(new PropertyModel { Name = "status", Type = "integer" });
        schema.Properties.Add(new PropertyModel { Name = "detail", Type = "string" });

        return schema;
    }

    /// <summary>A Smithy error shape: <c>@error</c> and a required message.</summary>
    private static SchemaModel ErrorShape(string name)
    {
        var schema = new SchemaModel
        {
            Name = name,
            Kind = SchemaKind.Object,
            IsErrorShape = true,
        };

        schema.Properties.Add(
            new PropertyModel
            {
                Name = "message",
                Type = "string",
                IsRequired = true,
            }
        );
        schema.Required.Add("message");

        return schema;
    }

    private static SchemaModel Plain(string name)
    {
        var schema = new SchemaModel { Name = name, Kind = SchemaKind.Object };

        schema.Properties.Add(
            new PropertyModel
            {
                Name = "code",
                Type = "string",
                IsRequired = true,
            }
        );
        schema.Required.Add("code");

        return schema;
    }

    /// <summary>A problem with an <c>errors</c> member, as <paramref name="errors"/> declares it.</summary>
    private static SchemaModel ValidationProblem(PropertyModel errors)
    {
        var schema = Problem();

        schema.Name = "ValidationProblem";
        errors.Name = "errors";
        schema.Properties.Add(errors);

        return schema;
    }

    /// <summary>One entry of an <c>errors</c> array.</summary>
    private static SchemaModel FieldError(params string[] extraRequired)
    {
        var schema = new SchemaModel { Name = "FieldError", Kind = SchemaKind.Object };

        foreach (var name in new[] { "field", "message" }.Concat(extraRequired))
        {
            schema.Properties.Add(
                new PropertyModel
                {
                    Name = name,
                    Type = "string",
                    IsRequired = true,
                }
            );
            schema.Required.Add(name);
        }

        schema.Properties.Add(new PropertyModel { Name = "code", Type = "string" });

        return schema;
    }

    private const string Validation =
        "value is global::Hardened.Requests.Runtime.Validation.RequestValidationError validation";

    private const string Helpers =
        "global::Hardened.Requests.Runtime.Validation.DeclaredValidationBody";

    private static ErrorResponseModel Error(int status, string schema) =>
        new() { StatusCode = status, Ref = "#/components/schemas/" + schema };

    /// <summary>An error the build generates a type for, as the allocator names a Smithy one.</summary>
    private static ErrorResponseModel Named(int status, string schema) =>
        new()
        {
            StatusCode = status,
            Ref = "#/components/schemas/" + schema,
            Name = schema,
            TypeName = schema + "Error",
            ExceptionTypeName = schema + "Exception",
        };

    private static string? Conversions(
        IReadOnlyList<SchemaModel> schemas,
        params ErrorResponseModel[] errors
    )
    {
        var operation = new OperationModel
        {
            OperationId = "getVan",
            Path = "/vans/{vin}",
            HttpMethod = "GET",
            ResponseRef = "#/components/schemas/Van",
            SuccessStatusCode = 200,
            SuccessResponses =
            {
                new SuccessResponseModel { StatusCode = 200, Ref = "#/components/schemas/Van" },
            },
            Parameters = new List<ParameterModel>
            {
                new()
                {
                    Name = "vin",
                    In = "path",
                    IsRequired = true,
                    Type = "string",
                },
            },
        };

        operation.ErrorResponses.AddRange(errors);

        var spec = new ServiceSpecModel
        {
            FileName = "fleet",
            ResponseModel = SpecResponseModel.Throws,
            Schemas = [Van(), .. schemas],
            Services = new List<ServiceModel>
            {
                new()
                {
                    Tag = "Van",
                    Operations = new List<OperationModel> { operation },
                },
            },
        };

        return SpecHandlerModelBuilder
            .BuildModels(
                spec,
                "Fleet.Models",
                "Fleet.Services",
                "Fleet.Generated",
                "Fleet.Validation"
            )
            .Single()
            .ResponseInformation.DeclaredErrorConversionsExpression;
    }

    /// <summary>
    /// A Smithy error shape takes the record's detail as its message, or the title where the
    /// record has no detail.
    /// </summary>
    [VerifyTest]
    public void AnErrorShapeIsBuiltFromTheRecordsDetail()
    {
        Assert.Equal(
            Dictionary
                + "{ 404, value => value is global::Hardened.Web.Runtime.Responses.NotFound record"
                + " ? new global::Fleet.Models.VanNotFound((record.Detail ?? record.Title)) : null } }",
            Conversions([ErrorShape("VanNotFound")], Named(404, "VanNotFound"))
        );
    }

    /// <summary>A problem body is built from the record's four members.</summary>
    [VerifyTest]
    public void AProblemIsBuiltFromTheRecordsMembers()
    {
        Assert.Equal(
            Dictionary
                + "{ 404, value => value is global::Hardened.Web.Runtime.Responses.NotFound record"
                + " ? new global::Fleet.Models.Problem(record.Type, record.Title, record.Status, record.Detail)"
                + " : null } }",
            Conversions([Problem()], Error(404, "Problem"))
        );
    }

    /// <summary>One entry per status, in status order.</summary>
    [VerifyTest]
    public void EachConvertibleStatusHasAnEntry()
    {
        var conversions = Conversions(
            [Problem(), ErrorShape("VanTaken")],
            Named(409, "VanTaken"),
            Error(404, "Problem")
        );

        Assert.NotNull(conversions);
        Assert.True(
            conversions.IndexOf("{ 404,", System.StringComparison.Ordinal)
                < conversions.IndexOf("{ 409,", System.StringComparison.Ordinal)
        );
        Assert.Contains("global::Hardened.Web.Runtime.Responses.Conflict record", conversions);
    }

    /// <summary>
    /// Two errors at one status leave a thrown record meaning neither, so the status converts
    /// nothing.
    /// </summary>
    [VerifyTest]
    public void TwoErrorsAtOneStatusConvertNeither()
    {
        Assert.Null(
            Conversions(
                [ErrorShape("VanNotFound"), ErrorShape("FleetNotFound")],
                Named(404, "VanNotFound"),
                Named(404, "FleetNotFound")
            )
        );
    }

    /// <summary>A body with a required member no record holds is not built from one.</summary>
    [VerifyTest]
    public void ABodyARecordCannotFillHasNoConversion()
    {
        Assert.Null(Conversions([Plain("ApiError")], Error(404, "ApiError")));
    }

    /// <summary>
    /// A problem at the validation status with no <c>errors</c> member takes the field errors'
    /// summary in its <c>detail</c>, beside the conversion from the thrown record.
    /// </summary>
    [VerifyTest]
    public void AProblemAtTheValidationStatusTakesTheSummaryInItsDetail()
    {
        Assert.Equal(
            Dictionary
                + "{ 400, value => value is global::Hardened.Web.Runtime.Responses.BadRequest record"
                + " ? new global::Fleet.Models.Problem(record.Type, record.Title, record.Status, record.Detail)"
                + " : "
                + Validation
                + " ? new global::Fleet.Models.Problem(global::Hardened.Web.Runtime.Responses.ProblemTypes.BadRequest,"
                + " \"Bad Request\", 400, "
                + Helpers
                + ".Summary(validation)) : null } }",
            Conversions([Problem()], Error(400, "Problem"))
        );
    }

    /// <summary>
    /// ASP.NET Core's <c>ValidationProblemDetails.errors</c>: a map from each field to an array of
    /// its messages, which generates as a map of <c>JsonElement</c>.
    /// </summary>
    [VerifyTest]
    public void AnErrorsMapOfArraysTakesEachFieldsMessages()
    {
        var conversions = Conversions(
            [
                ValidationProblem(
                    new PropertyModel
                    {
                        Type = "object",
                        IsDictionary = true,
                        DictionaryValueType = "array",
                    }
                ),
            ],
            Error(400, "ValidationProblem")
        );

        Assert.Contains(
            Validation
                + " ? new global::Fleet.Models.ValidationProblem(global::Hardened.Web.Runtime.Responses.ProblemTypes.BadRequest,"
                + " \"Bad Request\", 400, validation.Detail, "
                + Helpers
                + ".MessageArraysByField(validation))",
            conversions
        );
    }

    [VerifyTest]
    public void AnErrorsMapOfStringsTakesEachFieldsMessages()
    {
        var conversions = Conversions(
            [
                ValidationProblem(
                    new PropertyModel
                    {
                        Type = "object",
                        IsDictionary = true,
                        DictionaryValueType = "string",
                    }
                ),
            ],
            Error(400, "ValidationProblem")
        );

        Assert.Contains(Helpers + ".MessagesByField(validation))", conversions);
    }

    [VerifyTest]
    public void AnErrorsArrayOfStringsTakesOneLinePerFieldError()
    {
        var conversions = Conversions(
            [ValidationProblem(new PropertyModel { IsArray = true, ArrayItemsType = "string" })],
            Error(400, "ValidationProblem")
        );

        Assert.Contains(Helpers + ".Lines(validation))", conversions);
    }

    /// <summary>
    /// An array of objects is built one entry per field error, each member by its name.
    /// </summary>
    [VerifyTest]
    public void AnErrorsArrayOfObjectsIsBuiltPerFieldError()
    {
        var conversions = Conversions(
            [
                ValidationProblem(
                    new PropertyModel
                    {
                        IsArray = true,
                        ArrayItemsRef = "#/components/schemas/FieldError",
                    }
                ),
                FieldError(),
            ],
            Error(400, "ValidationProblem")
        );

        Assert.Contains(
            Helpers
                + ".Items(validation, error => new global::Fleet.Models.FieldError("
                + "error.Field, error.Message, error.Code)))",
            conversions
        );
    }

    /// <summary>
    /// An entry with a required member no field error holds cannot be built, so the summary goes
    /// in <c>detail</c> instead.
    /// </summary>
    [VerifyTest]
    public void AnErrorsArrayItCannotBuildLeavesTheSummaryInDetail()
    {
        var conversions = Conversions(
            [
                ValidationProblem(
                    new PropertyModel
                    {
                        IsArray = true,
                        ArrayItemsRef = "#/components/schemas/FieldError",
                    }
                ),
                FieldError("severity"),
            ],
            Error(400, "ValidationProblem")
        );

        Assert.Contains(Helpers + ".Summary(validation), default)", conversions);
    }

    /// <summary>A Smithy error shape takes the summary in its message.</summary>
    [VerifyTest]
    public void AnErrorShapeAtTheValidationStatusTakesTheSummaryInItsMessage()
    {
        var conversions = Conversions([ErrorShape("InvalidVan")], Named(400, "InvalidVan"));

        Assert.Contains(
            Validation
                + " ? new global::Fleet.Models.InvalidVan("
                + Helpers
                + ".Summary(validation))",
            conversions
        );
    }

    /// <summary>
    /// A declared 422 is where validation failures answer, so the 400 beside it takes no
    /// validation error.
    /// </summary>
    [VerifyTest]
    public void ADeclared422IsTheStatusThatTakesTheValidationError()
    {
        var conversions = Conversions([Problem()], Error(400, "Problem"), Error(422, "Problem"));

        Assert.NotNull(conversions);

        var at422 = conversions.IndexOf("{ 422,", System.StringComparison.Ordinal);

        Assert.DoesNotContain("RequestValidationError", conversions.Substring(0, at422));
        Assert.Contains(Validation, conversions.Substring(at422));
    }

    /// <summary>A body with no member to carry the field errors is not built from them.</summary>
    [VerifyTest]
    public void ABodyWithNowhereForTheFieldErrorsTakesNoValidationError()
    {
        var schema = new SchemaModel { Name = "ApiError", Kind = SchemaKind.Object };

        schema.Properties.Add(new PropertyModel { Name = "code", Type = "string" });

        Assert.Null(Conversions([schema], Error(400, "ApiError")));
    }
}
