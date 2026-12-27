using Hardened.Generation;
using Hardened.Idl;
using Hardened.SourceGeneration.Testing;
using Xunit;

namespace Hardened.OpenApi.SourceGenerator.Tests;

/// <summary>
/// A specification's <c>default</c> reaching the generated code.
/// </summary>
/// <remarks>
/// It was never read. Every optional parameter and property got <c>= default</c> whatever the
/// document said, so a spec declaring <c>default: 25</c> produced a handler that saw null.
/// </remarks>
public class DefaultValueTests
{
    [VerifyTest]
    [Row("25", "int", "25")]
    [Row("asc", "string", "\"asc\"")]
    [Row("true", "bool", "true")]
    [Row("false", "bool", "false")]
    [Row("0.5", "double", "0.5")]
    [Row("0.5", "float", "0.5f")]
    [Row("1.25", "decimal", "1.25m")]
    public void ValuesWithAConstantFormAreRendered(string value, string csType, string expected)
    {
        Assert.Equal(expected, DefaultLiteral.Format(value, csType));
    }

    [VerifyTest]
    public void StringsAreEscaped()
    {
        Assert.Equal(
            "\"a \\\"quoted\\\" value\"",
            DefaultLiteral.Format("a \"quoted\" value", "string")
        );
    }

    /// <summary>
    /// C# requires an optional parameter's default to be a compile-time constant, so a date has no
    /// representation whatever the spec says — a constructor call is not a constant.
    /// </summary>
    [VerifyTest]
    [Row("DateTime")]
    [Row("DateOnly")]
    [Row("byte[]")]
    public void TypesWithNoConstantFormAreDeclined(string csType)
    {
        Assert.Null(DefaultLiteral.Format("2020-01-01T00:00:00Z", csType));
    }

    /// <summary>A value that does not parse as its declared type is declined rather than emitted.</summary>
    [VerifyTest]
    public void AValueThatDoesNotFitItsTypeIsDeclined()
    {
        Assert.Null(DefaultLiteral.Format("not-a-number", "int"));
        Assert.Null(DefaultLiteral.Format("maybe", "bool"));
    }

    [VerifyTest]
    public void NoDeclaredDefaultRendersNothing()
    {
        Assert.Null(DefaultLiteral.Format(null, "int"));
    }

    [VerifyTest]
    public void RecordPropertiesCarryTheirDeclaredDefaults()
    {
        var generated = OpenApiGenerator
            .Run(Specs.DeclaredDefaults)
            .AssertNoErrors()
            .SourceContaining("petstore.g.cs");

        Assert.Contains("""string? Label = "unnamed" """.TrimEnd(), generated);
        Assert.Contains("int? Size = 10", generated);
        Assert.Contains("double? Ratio = 0.5", generated);
        Assert.Contains("bool? Enabled = true", generated);
    }

    /// <summary>
    /// A date default falls back to the type's own default rather than emitting something that
    /// does not compile.
    /// </summary>
    [VerifyTest]
    public void ADefaultWithNoConstantFormFallsBack()
    {
        var generated = OpenApiGenerator
            .Run(Specs.DeclaredDefaults)
            .AssertNoErrors()
            .SourceContaining("petstore.g.cs");

        Assert.Contains("DateTimeOffset? Since = default", generated);
    }

    /// <summary>
    /// The binder is where a declared default actually changes behaviour: an absent query value
    /// arrives as the specification's default rather than as null.
    /// </summary>
    [VerifyTest]
    public void TheBinderParsesQueryParametersWithTheirDeclaredDefaults()
    {
        var result = OpenApiGenerator.Run(Specs.DeclaredDefaults).AssertNoErrors();

        var handler = result.SourceContaining("ThingController_ListThings");

        Assert.Contains("ParseWithDefault", handler);
        Assert.Contains("25", handler);
        Assert.Contains("\"asc\"", handler);
    }

    /// <summary>
    /// An absent value binds to the default, so the handler never sees null and the parameter is
    /// the non-nullable type, in the service interface and in the binder alike.
    /// </summary>
    [VerifyTest]
    public void AParameterWithADeclaredDefaultIsNotNullable()
    {
        var result = OpenApiGenerator.Run(Specs.DeclaredDefaults).AssertNoErrors();

        var generated = result.SourceContaining("petstore.g.cs");
        var handler = result.SourceContaining("ThingController_ListThings");

        Assert.Contains("ListThings(int limit, string sort, bool verbose)", generated);
        Assert.Contains("ParseWithDefault<int>(", handler);
        Assert.Contains("ParseWithDefault<string>(", handler);
        Assert.Contains("ParseWithDefault<bool>(", handler);
    }

    /// <summary>
    /// <c>nullable: true</c> still admits null, so a client may send one, and a default the binder
    /// cannot pass leaves an absent value null.
    /// </summary>
    [VerifyTest]
    [Row("schema: { type: integer, nullable: true, default: 5 }", "int?")]
    [Row("schema: { type: string, format: date, default: \"2020-01-01\" }", "DateOnly?")]
    [Row("schema: { type: integer }", "int?")]
    [Row("required: true\n          schema: { type: integer, default: 5 }", "int")]
    public void OnlyABoundDefaultMakesAnOptionalParameterNonNullable(
        string declaration,
        string expected
    )
    {
        var spec = $$"""
            openapi: "3.0.0"
            info: { title: Things, version: "1.0" }
            paths:
              /things:
                get:
                  tags: [Thing]
                  operationId: listThings
                  parameters:
                    - name: since
                      in: query
                      {{declaration}}
                  responses:
                    '204':
                      description: none
            """;

        var model = OpenApiSpecParser.Parse(spec, "test", CancellationToken.None);

        Assert.NotNull(model);

        var parameter = model!.Services.Single().Operations.Single().Parameters.Single();
        var type = TypeMapper.MapParameterToCSharpType(parameter);

        Assert.Equal(expected, parameter.IsCSharpNullable ? type + "?" : type);
    }
}
