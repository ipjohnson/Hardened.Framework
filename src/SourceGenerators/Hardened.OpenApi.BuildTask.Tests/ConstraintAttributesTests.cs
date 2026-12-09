using System.Collections.Generic;
using System.Linq;
using Hardened.Generation.Models;
using Hardened.Idl.Validation;
using Xunit;

namespace Hardened.OpenApi.BuildTask.Tests;

/// <summary>
/// OpenAPI's constraint keywords becoming ValidationModules attributes.
/// </summary>
/// <remarks>
/// <para>
/// At <b>48% line coverage</b>, and what was dark is the half that matters: every guard here exists
/// because a real published specification produced code that did not compile. The doc comments name
/// them — Box puts <c>minimum</c> on a string, Vercel puts an <c>enum</c> on a member that fell back
/// to <c>JsonElement</c>, OpenAI types parameters as generated enums. Each one is a CS0019 or CS0037
/// in a generated file, from a spec that is not wrong.
/// </para>
/// <para>
/// So these tests are mostly about what is <em>not</em> emitted. A guard that stops firing does not
/// fail a test that only checks the happy path — it fails a consumer's build.
/// </para>
/// </remarks>
public class ConstraintAttributesTests
{
    private static PatternRegistry Patterns() =>
        new(EmitterHarness.RootNamespace + ".Validation", "petstore");

    private static PropertyModel Property(
        int? minLength = null,
        int? maxLength = null,
        decimal? minimum = null,
        decimal? maximum = null,
        bool exclusiveMinimum = false,
        bool exclusiveMaximum = false,
        string? pattern = null,
        int? minItems = null,
        int? maxItems = null,
        List<string>? enumValues = null
    ) =>
        new()
        {
            Name = "value",
            MinLength = minLength,
            MaxLength = maxLength,
            Minimum = minimum,
            Maximum = maximum,
            ExclusiveMinimum = exclusiveMinimum,
            ExclusiveMaximum = exclusiveMaximum,
            Pattern = pattern,
            MinItems = minItems,
            MaxItems = maxItems,
            EnumValues = enumValues,
        };

    private static IReadOnlyList<ConstraintAttributes.Model> For(
        PropertyModel property,
        string csType,
        bool required = false
    ) => ConstraintAttributes.ForProperty(property, required, Patterns(), csType);

    private static IReadOnlyList<string> Names(
        IReadOnlyList<ConstraintAttributes.Model> attributes
    ) => attributes.Select(attribute => attribute.Type.Name).ToList();

    private static ConstraintAttributes.Model Single(
        IReadOnlyList<ConstraintAttributes.Model> attributes,
        string name
    ) => Assert.Single(attributes, attribute => attribute.Type.Name == name);

    #region required

    [VerifyTest]
    public void RequiredIsEmittedWhenTheCallerSaysSo()
    {
        Assert.Contains("RequiredAttribute", Names(For(Property(), "string", required: true)));
    }

    [VerifyTest]
    public void RequiredIsNotEmittedOtherwise()
    {
        Assert.DoesNotContain("RequiredAttribute", Names(For(Property(), "string")));
    }

    /// <summary>
    /// A description's <c>required</c> says the member is present, and <c>""</c> is present. Left
    /// to ValidationModules' default, <c>"subject": ""</c> against <c>minLength: 1</c> reported
    /// <c>required</c> rather than <c>string_length</c>.
    /// </summary>
    [VerifyTest]
    public void ARequiredStringAllowsAnEmptyOne()
    {
        Assert.Equal(
            new[] { "AllowEmptyStrings = true" },
            Single(For(Property(), "string", required: true), "RequiredAttribute").Arguments
        );
    }

    [VerifyTest]
    public void RequiredOnAnythingButAStringTakesNoArguments()
    {
        Assert.Empty(
            Single(For(Property(), "List<string>", required: true), "RequiredAttribute").Arguments
        );
    }

    /// <summary>
    /// Requiredness comes from the caller, not the facets — the caller is the one that knows the
    /// C# type. A non-nullable value type can never be absent, and the validation generator answers
    /// <c>[Required]</c> on one with <c>value.petId is null</c> against a <c>long</c>: CS0037.
    /// </summary>
    [VerifyTest]
    public void TheFacetsDoNotDecideRequiredness()
    {
        Assert.DoesNotContain("RequiredAttribute", Names(For(Property(minLength: 1), "long")));
    }

    #endregion

    #region string length

    [VerifyTest]
    public void AStringWithBothLengthBoundsGetsStringLength()
    {
        Assert.Equal(
            ["Min = 1", "Max = 64"],
            Single(
                For(Property(minLength: 1, maxLength: 64), "string"),
                "StringLengthAttribute"
            ).Arguments
        );
    }

    /// <summary>
    /// Named arguments, because a spec may set one bound and not the other while the positional
    /// constructor takes both.
    /// </summary>
    [VerifyTest]
    public void OnlyTheDeclaredBoundIsWritten()
    {
        Assert.Equal(
            ["Max = 64"],
            Single(For(Property(maxLength: 64), "string"), "StringLengthAttribute").Arguments
        );

        Assert.Equal(
            ["Min = 1"],
            Single(For(Property(minLength: 1), "string"), "StringLengthAttribute").Arguments
        );
    }

    [VerifyTest]
    public void NoLengthBoundEmitsNoStringLength()
    {
        Assert.DoesNotContain("StringLengthAttribute", Names(For(Property(), "string")));
    }

    /// <summary>
    /// A length cannot be read off a type that has none.
    /// </summary>
    [VerifyTest]
    [Row("int")]
    [Row("long")]
    [Row("JsonElement")]
    [Row("List<string>")]
    public void ALengthBoundOnANonStringTypeIsDropped(string csType)
    {
        Assert.DoesNotContain(
            "StringLengthAttribute",
            Names(For(Property(minLength: 1, maxLength: 64), csType))
        );
    }

    #endregion

    #region numeric range

    [VerifyTest]
    [Row("int")]
    [Row("long")]
    [Row("double")]
    [Row("decimal")]
    [Row("float")]
    [Row("short")]
    [Row("byte")]
    public void ANumericTypeWithBoundsGetsRange(string csType)
    {
        Assert.Contains("RangeAttribute", Names(For(Property(minimum: 1, maximum: 10), csType)));
    }

    /// <summary>
    /// Box declares <c>minimum</c> on a string. Emitted, the generated comparison is CS0019.
    /// </summary>
    [VerifyTest]
    [Row("string")]
    [Row("JsonElement")]
    [Row("List<int>")]
    public void ANumericBoundOnANonNumericTypeIsDropped(string csType)
    {
        Assert.DoesNotContain(
            "RangeAttribute",
            Names(For(Property(minimum: 1, maximum: 10), csType))
        );
    }

    /// <summary>
    /// An absent bound is omitted, the way every other bounded constraint here writes its bounds.
    /// It used to become the decimal extreme, because this file claimed Range had no
    /// partially-bounded form - so <c>minimum: 5</c> validated as "must be between 5 and
    /// 7.92281625142643E+28", and the single-bound message templates ValidationModules shipped
    /// against that exact symptom never engaged.
    /// </summary>
    [VerifyTest]
    public void AnAbsentBoundIsOmitted()
    {
        var arguments = Single(For(Property(minimum: 5), "int"), "RangeAttribute").Arguments;

        Assert.Equal(new[] { "Min = 5" }, arguments);
    }

    [VerifyTest]
    public void AnAbsentLowerBoundIsOmittedToo()
    {
        var arguments = Single(For(Property(maximum: 10), "int"), "RangeAttribute").Arguments;

        Assert.Equal(new[] { "Max = 10" }, arguments);
    }

    /// <summary>
    /// The exclusive flag rides beside a single bound, which is what lets the exclusive
    /// single-bound message templates engage.
    /// </summary>
    [VerifyTest]
    public void AnExclusiveSingleBoundKeepsItsFlag()
    {
        var arguments = Single(
            For(Property(minimum: 0, exclusiveMinimum: true), "double"),
            "RangeAttribute"
        ).Arguments;

        Assert.Equal(new[] { "Min = 0", "ExclusiveMin = true" }, arguments);
    }

    [VerifyTest]
    public void ExclusiveBoundsAreNamedArgumentsAfterTheBounds()
    {
        var arguments = Single(
            For(
                Property(minimum: 1, maximum: 10, exclusiveMinimum: true, exclusiveMaximum: true),
                "int"
            ),
            "RangeAttribute"
        ).Arguments;

        Assert.Equal(
            new[] { "Min = 1", "Max = 10", "ExclusiveMin = true", "ExclusiveMax = true" },
            arguments
        );
    }

    [VerifyTest]
    public void AnInclusiveBoundWritesNoExclusiveFlag()
    {
        var arguments = Single(
            For(Property(minimum: 1, maximum: 10), "int"),
            "RangeAttribute"
        ).Arguments;

        Assert.Equal(new[] { "Min = 1", "Max = 10" }, arguments);
    }

    /// <summary>
    /// Invariant culture, or a machine with a comma decimal separator emits <c>1,5</c> and the
    /// generated file does not parse.
    /// </summary>
    [VerifyTest]
    public void AFractionalBoundIsWrittenInvariant()
    {
        Assert.Equal(
            "Min = 1.5",
            Single(For(Property(minimum: 1.5m, maximum: 10), "double"), "RangeAttribute").Arguments[
                0
            ]
        );
    }

    #endregion

    #region pattern

    [VerifyTest]
    public void AStringWithAPatternGetsPatternInItsReferenceForm()
    {
        var arguments = Single(
            For(Property(pattern: "^[a-z]+$"), "string"),
            "PatternAttribute"
        ).Arguments;

        Assert.Equal(2, arguments.Count);
        Assert.StartsWith("typeof(global::", arguments[0]);
        Assert.StartsWith("nameof(global::", arguments[1]);
    }

    /// <summary>
    /// A pattern .NET's engine will not take is reported against the spec rather than emitted into
    /// a member that cannot be generated.
    /// </summary>
    [VerifyTest]
    public void APatternTheRuntimeRefusesEmitsNoAttribute()
    {
        Assert.DoesNotContain(
            "PatternAttribute",
            Names(For(Property(pattern: @"^[a-zA-Z0-9\-\_]+$"), "string"))
        );
    }

    [VerifyTest]
    [Row("int")]
    [Row("JsonElement")]
    public void APatternOnANonStringTypeIsDropped(string csType)
    {
        Assert.DoesNotContain(
            "PatternAttribute",
            Names(For(Property(pattern: "^[a-z]+$"), csType))
        );
    }

    [VerifyTest]
    public void AnEmptyPatternEmitsNothing()
    {
        Assert.DoesNotContain("PatternAttribute", Names(For(Property(pattern: ""), "string")));
    }

    #endregion

    #region item count

    [VerifyTest]
    [Row("List<string>")]
    [Row("Dictionary<string, int>")]
    [Row("string[]")]
    public void ACountedTypeWithBoundsGetsItemCount(string csType)
    {
        Assert.Equal(
            ["Min = 1", "Max = 5"],
            Single(For(Property(minItems: 1, maxItems: 5), csType), "ItemCountAttribute").Arguments
        );
    }

    /// <summary>
    /// An array whose element type cannot be named degrades to <c>JsonElement</c>, and
    /// <c>[ItemCount]</c> then draws <c>value.X.Count</c> against a struct with no such member.
    /// </summary>
    [VerifyTest]
    [Row("JsonElement")]
    [Row("string")]
    [Row("int")]
    public void AnItemBoundOnATypeWithNoCountIsDropped(string csType)
    {
        Assert.DoesNotContain(
            "ItemCountAttribute",
            Names(For(Property(minItems: 1, maxItems: 5), csType))
        );
    }

    #endregion

    #region allowed values

    [VerifyTest]
    public void AStringEnumBecomesAllowedValues()
    {
        Assert.Equal(
            ["\"available\"", "\"pending\""],
            Single(
                For(Property(enumValues: ["available", "pending"]), "string"),
                "AllowedValuesAttribute"
            ).Arguments
        );
    }

    /// <summary>
    /// A parameter whose schema is a <c>$ref</c> to an enum is typed as the generated enum, and
    /// <c>[AllowedValues]</c> then compares that enum against string literals — CS0019, once per
    /// member. OpenAI's specification does this.
    /// </summary>
    [VerifyTest]
    [Row("PetStatus")]
    [Row("JsonElement")]
    [Row("int")]
    public void AnEnumOnANonStringTypeIsDropped(string csType)
    {
        Assert.DoesNotContain(
            "AllowedValuesAttribute",
            Names(For(Property(enumValues: ["available"]), csType))
        );
    }

    [VerifyTest]
    public void AnEmptyEnumEmitsNothing()
    {
        Assert.DoesNotContain(
            "AllowedValuesAttribute",
            Names(For(Property(enumValues: []), "string"))
        );
    }

    [VerifyTest]
    public void AnAllowedValueContainingAQuoteIsEscaped()
    {
        Assert.Equal(
            ["\"say \\\"hi\\\"\"", "\"back\\\\slash\""],
            Single(
                For(Property(enumValues: ["say \"hi\"", "back\\slash"]), "string"),
                "AllowedValuesAttribute"
            ).Arguments
        );
    }

    #endregion

    [VerifyTest]
    public void APropertyWithNoConstraintsGetsNoAttributes()
    {
        Assert.Empty(For(Property(), "string"));
    }

    [VerifyTest]
    public void EveryAttributeComesFromTheConstraintsNamespace()
    {
        var attributes = For(
            Property(minLength: 1, maxLength: 5, pattern: "^[a-z]+$", enumValues: ["a"]),
            "string",
            required: true
        );

        Assert.NotEmpty(attributes);
        Assert.All(
            attributes,
            attribute => Assert.Equal("ValidationModules.Constraints", attribute.Type.Namespace)
        );
    }

    [VerifyTest]
    public void ValidateNestedNamesTheNestedAttribute()
    {
        Assert.Equal("ValidateNestedAttribute", ConstraintAttributes.ValidateNested().Name);
        Assert.Equal(
            "ValidationModules.Constraints",
            ConstraintAttributes.ValidateNested().Namespace
        );
    }

    /// <summary>
    /// A parameter goes through the same builder as a property, so the guards cannot be enforced on
    /// request bodies and skipped on query strings — the failure the shared facets interface was
    /// introduced to prevent.
    /// </summary>
    [VerifyTest]
    public void AParameterIsBuiltByTheSameRules()
    {
        var parameter = new ParameterModel
        {
            Name = "status",
            MinLength = 1,
            MaxLength = 8,
        };

        Assert.Equal(
            ["Min = 1", "Max = 8"],
            Single(
                ConstraintAttributes.ForParameter(parameter, false, "string", Patterns()),
                "StringLengthAttribute"
            ).Arguments
        );
    }

    [VerifyTest]
    public void AParameterBoundOnANonStringTypeIsDroppedToo()
    {
        var parameter = new ParameterModel
        {
            Name = "limit",
            MinLength = 1,
            MaxLength = 8,
        };

        Assert.Empty(ConstraintAttributes.ForParameter(parameter, false, "int", Patterns()));
    }
}
