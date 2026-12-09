using Xunit;

namespace Hardened.CloudEvents.Tests;

public class CloudEventRoutesTests
{
    [VerifyTest]
    public void AnEventRoutesOnSourceAndType()
    {
        var cloudEvent = new CloudEvent("1.0", "1", "com.acme.orders", "OrderPlaced");

        Assert.Equal("/com.acme.orders/OrderPlaced", CloudEventRoutes.Event(cloudEvent));
        Assert.Equal("EVENT", CloudEventRoutes.EventScheme);
    }

    [VerifyTest]
    [Row("//pubsub.googleapis.com/projects/p/topics/orders", "orders")]
    [Row("projects/p/topics/orders/", "orders")]
    [Row("orders", "orders")]
    [Row("", "")]
    [Row(null, "")]
    public void TheLastSegmentIsTheResourcesOwnName(string? value, string expected)
    {
        Assert.Equal(expected, CloudEventRoutes.LastSegment(value));
    }
}
