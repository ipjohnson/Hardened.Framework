using System.Text;
using Hardened.Shared.Runtime.Collections;
using Xunit;

namespace Hardened.Shared.Runtime.Tests.Collections;

public class StringBuilderPoolServiceTests
{
    [VerifyTest]
    public void GetSameStringBuilder()
    {
        var poolService = new StringBuilderPool();
        StringBuilder builder;

        using (var builderHolder = poolService.Get())
        {
            builder = builderHolder.Item;
        }

        using (var secondBuilderHolder = poolService.Get())
        {
            Assert.Same(builder, secondBuilderHolder.Item);
        }
    }

    [VerifyTest]
    public void GetMultipleBuilders()
    {
        var poolService = new StringBuilderPool();
        using var builderHolder = poolService.Get();
        using var builderHolder2 = poolService.Get();

        Assert.NotSame(builderHolder, builderHolder2);
    }

    [VerifyTest]
    public void ClearStringBuilderUponReturn()
    {
        var poolService = new StringBuilderPool();
        StringBuilder builder;

        using (var builderHolder = poolService.Get())
        {
            builder = builderHolder.Item;

            builder.Append("Some String");

            Assert.True(builder.Length > 0);
        }

        Assert.Equal(0, builder.Length);
    }
}
