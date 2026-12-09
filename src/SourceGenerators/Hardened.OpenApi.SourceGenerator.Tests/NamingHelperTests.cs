using Hardened.Generation;
using Hardened.Idl;
using Xunit;

namespace Hardened.OpenApi.SourceGenerator.Tests;

public class NamingHelperTests
{
    [VerifyTest]
    [Row("petStore", "PetStore")]
    [Row("pet_store", "PetStore")]
    [Row("pet-store", "PetStore")]
    [Row("Pet", "Pet")]
    [Row("", "Empty")]
    public void ToPascalCase(string input, string expected)
    {
        Assert.Equal(expected, NamingHelper.ToPascalCase(input));
    }

    [VerifyTest]
    [Row("PetStore", "petStore")]
    [Row("Pet", "pet")]
    public void ToCamelCase(string input, string expected)
    {
        Assert.Equal(expected, NamingHelper.ToCamelCase(input));
    }

    [VerifyTest]
    [Row("class", "@class")]
    [Row("name", "name")]
    [Row("string", "@string")]
    public void EscapeIdentifier(string input, string expected)
    {
        Assert.Equal(expected, NamingHelper.EscapeIdentifier(input));
    }

    [VerifyTest]
    [Row("Pet", "IPetService")]
    [Row("Recipe", "IRecipeService")]
    public void ToInterfaceName(string tag, string expected)
    {
        Assert.Equal(expected, NamingHelper.ToInterfaceName(tag));
    }

    [VerifyTest]
    [Row("Pet", "PetController")]
    [Row("Recipe", "RecipeController")]
    public void ToControllerName(string tag, string expected)
    {
        Assert.Equal(expected, NamingHelper.ToControllerName(tag));
    }
}
