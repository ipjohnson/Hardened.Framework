using System.Collections.Generic;
using System.Linq;
using Hardened.Generation.Models;

namespace Hardened.Generation;

/// <summary>
/// Where a contract's own validation body carries the field errors, decided once for the
/// generator that fills it and the diagnostic that warns when it cannot.
/// </summary>
/// <remarks>
/// <para>
/// An operation that declares a body at its validation status answers a validation failure with
/// that body, because the document publishes that body there. The shared instance
/// <see cref="DefaultErrorBody"/> builds holds the status and nothing about the request, so a
/// contract declaring a <c>Problem</c> at 400 answered every failed request with
/// <c>{"title":"Bad Request","status":400}</c> and dropped the fields to fix.
/// </para>
/// <para>
/// The carriers, in order. An <c>errors</c> member that is an array or a map, which is where
/// ASP.NET Core's <c>ValidationProblemDetails</c> puts them. Otherwise a <c>detail</c> string, or
/// the <c>message</c> of a Smithy error shape, which takes the errors' summary.
/// </para>
/// </remarks>
internal static class ValidationErrorBody
{
    /// <summary>The type the generated conversion matches the value against.</summary>
    public const string ErrorType =
        "global::Hardened.Requests.Runtime.Validation.RequestValidationError";

    /// <summary>The name the matched value is bound to in the generated conversion.</summary>
    public const string Error = "validation";

    private const string Helpers =
        "global::Hardened.Requests.Runtime.Validation.DeclaredValidationBody";

    /// <summary>
    /// The status a validation failure answers this operation with: the 422 it declares, or 400.
    /// </summary>
    public static int Status(OperationModel operation) =>
        operation.ErrorResponses.Any(error => error.StatusCode == 422) ? 422 : 400;

    /// <summary>
    /// Whether the operation reads anything a request can get wrong: a parameter or a body.
    /// </summary>
    public static bool CanFail(OperationModel operation) =>
        operation.Parameters.Count > 0
        || operation.RequestBodyRef != null
        || operation.RequestBodyType != null
        || operation.RequestBodyProperties.Count > 0;

    /// <summary>
    /// The schema a validation failure answers this operation with, or null where it answers
    /// <c>RequestValidationError</c>.
    /// </summary>
    /// <remarks>
    /// The first body the operation declares at <see cref="Status"/>, where a shared instance of it
    /// can be built. That is the body the handler info carries for the status, and the converter
    /// sends it wherever nothing fills it.
    /// </remarks>
    public static string? SchemaFor(OperationModel operation, IReadOnlyList<SchemaModel> schemas)
    {
        var status = Status(operation);

        foreach (var declared in DefaultErrorBody.DeclaredBodies(operation))
        {
            if (declared.StatusCode != status)
            {
                continue;
            }

            return DefaultErrorBody.Arguments(schemas, declared.SchemaName, status) != null
                ? declared.SchemaName
                : null;
        }

        return null;
    }

    /// <summary>
    /// The body's constructor arguments, read off the <see cref="RequestValidationError"/> bound
    /// as <see cref="Error"/>, or null where the body has no member to carry the field errors.
    /// </summary>
    public static IReadOnlyList<string>? Arguments(
        IReadOnlyList<SchemaModel> schemas,
        string schemaName,
        int statusCode,
        string modelsNamespace
    )
    {
        var schema = DefaultErrorBody.Find(schemas, schemaName);

        if (schema == null)
        {
            return null;
        }

        var errors = schema
            .Properties.Where(property => property.Name == "errors")
            .Select(property => Errors(property, schemas, modelsNamespace))
            .FirstOrDefault(expression => expression != null);

        var summary = Helpers + ".Summary(" + Error + ")";
        var carried = errors != null;

        var arguments = DefaultErrorBody.ArgumentsWith(
            schemas,
            schemaName,
            statusCode,
            (property, csType) =>
            {
                if (property.Name == "errors" && errors != null)
                {
                    return errors;
                }

                if (property.Name == "detail" && (csType == "string" || csType == "string?"))
                {
                    carried = true;

                    return errors != null ? Error + ".Detail" : summary;
                }

                if (schema.IsErrorShape && property.Name == "message" && csType == "string")
                {
                    carried = true;

                    return errors != null
                        ? "(" + Error + ".Detail ?? " + Error + ".Title)"
                        : summary;
                }

                return null;
            }
        );

        return carried ? arguments : null;
    }

    /// <summary>
    /// The expression that fills an <c>errors</c> member, or null where its type is not one the
    /// field errors can be written as.
    /// </summary>
    private static string? Errors(
        PropertyModel property,
        IReadOnlyList<SchemaModel> schemas,
        string modelsNamespace
    )
    {
        var csType = TypeMapper.MapPropertyToCSharpType(property);

        switch (csType)
        {
            case "List<string>":
                return Helpers + ".Lines(" + Error + ")";
            case "Dictionary<string, string>":
                return Helpers + ".MessagesByField(" + Error + ")";
            case "Dictionary<string, JsonElement>":
                return Helpers + ".MessageArraysByField(" + Error + ")";
        }

        if (!property.IsArray || property.ArrayItemsRef == null)
        {
            return null;
        }

        var itemName = TypeMapper.GetRefName(property.ArrayItemsRef);
        var item = DefaultErrorBody.Find(schemas, itemName);

        if (item == null || item.Kind != SchemaKind.Object)
        {
            return null;
        }

        var arguments = new List<string>();
        var filled = false;

        foreach (var member in SchemaShape.Constructor(item))
        {
            var value = FieldErrorMember(member);

            if (value != null)
            {
                filled = true;
                arguments.Add(value);
                continue;
            }

            if (member.HasDefault)
            {
                arguments.Add("default");
                continue;
            }

            return null;
        }

        if (!filled)
        {
            return null;
        }

        return Helpers
            + ".Items("
            + Error
            + ", error => new global::"
            + modelsNamespace
            + "."
            + NamingHelper.ToPascalCase(item.Name)
            + "("
            + string.Join(", ", arguments)
            + "))";
    }

    /// <summary>
    /// The member of one field error an item's member takes, by the item member's name.
    /// </summary>
    private static string? FieldErrorMember(PropertyModel member)
    {
        var csType = TypeMapper.MapPropertyToCSharpType(member);

        if (csType != "string" && csType != "string?")
        {
            return null;
        }

        switch (member.Name)
        {
            case "field":
            case "name":
            case "path":
                return "error.Field";
            case "code":
                return "error.Code";
            case "message":
            case "detail":
                return "error.Message";
            default:
                return null;
        }
    }
}
