using Hardened.Generation;
using Hardened.Generation.Models;
using Hardened.Idl;
using Hardened.OpenApi.SourceGenerator;
using Xunit;

namespace Hardened.OpenApi.BuildTask.Tests;

public class TypeMapperTests
{
    [VerifyTest]
    [Row("string", null, "string")]
    [Row("string", "date-time", "DateTimeOffset")]
    [Row("string", "date", "DateOnly")]
    [Row("string", "uuid", "string")]
    [Row("string", "byte", "byte[]")]
    [Row("string", "binary", "byte[]")]
    [Row("integer", null, "int")]
    [Row("integer", "int32", "int")]
    [Row("integer", "int64", "long")]
    [Row("number", "float", "float")]
    [Row("number", "double", "double")]
    [Row("number", "decimal", "decimal")]
    [Row("string", "number", "decimal")]
    [Row("number", null, "double")]
    [Row("boolean", null, "bool")]
    public void MapToCSharpType_BasicTypes(string type, string? format, string expected)
    {
        var result = TypeMapper.MapToCSharpType(type, format);
        Assert.Equal(expected, result);
    }

    /// <summary>
    /// H-20 from the 0.19.0-rc1000 trial: the value of a map and the item of an array parameter
    /// were mapped with a literal <c>null</c> format, so the one pair that needs the format to be
    /// exact - money - was binary floating point in both places and exact everywhere else.
    /// </summary>
    [VerifyTest]
    public void MapPropertyToCSharpType_KeepsTheFormatOfAMapValue()
    {
        var property = new PropertyModel
        {
            Name = "quotes",
            IsDictionary = true,
            DictionaryValueType = "number",
            DictionaryValueFormat = "decimal",
        };

        Assert.Equal("Dictionary<string, decimal>", TypeMapper.MapPropertyToCSharpType(property));
    }

    [VerifyTest]
    public void MapParameterToCSharpType_KeepsTheFormatOfAnArrayItem()
    {
        var parameter = new ParameterModel
        {
            Name = "amounts",
            IsArray = true,
            ArrayItemsType = "number",
            ArrayItemsFormat = "decimal",
        };

        Assert.Equal("List<decimal>", TypeMapper.MapParameterToCSharpType(parameter));
    }

    [VerifyTest]
    public void MapToCSharpType_WithRef_ReturnsTypeName()
    {
        var result = TypeMapper.MapToCSharpType(null, null, "#/components/schemas/Pet");
        Assert.Equal("Pet", result);
    }

    [VerifyTest]
    public void GetRefName_ExtractsLastSegment()
    {
        Assert.Equal("Pet", TypeMapper.GetRefName("#/components/schemas/Pet"));
        Assert.Equal(
            "CreatePetRequest",
            TypeMapper.GetRefName("#/components/schemas/CreatePetRequest")
        );
    }
}
