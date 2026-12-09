using System.Text;
using Hardened.Gcp.CloudRun.PubSub;
using Hardened.Gcp.CloudRun.Runtime.Envelopes;
using Hardened.Gcp.CloudRun.Runtime.Execution;
using Hardened.Requests.Runtime.QueryString;
using Hardened.Requests.Testing;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace Hardened.Gcp.CloudRun.Runtime.Tests.Envelopes;

/// <summary>
/// The push body, as Pub/Sub documents it, read into the request a handler meets.
/// </summary>
public class PubSubPushEnvelopeTests
{
    private static readonly PubSubPushEnvelope Envelope = new();

    private const string Full = """
        {
          "message": {
            "data": "eyJpZCI6ImEtMSJ9",
            "attributes": {"tenant": "acme", "Content-Type": "application/json"},
            "messageId": "2070443601311540",
            "message_id": "2070443601311540",
            "publishTime": "2021-02-26T19:13:55.749Z",
            "publish_time": "2021-02-26T19:13:55.749Z",
            "orderingKey": "customer-7"
          },
          "subscription": "projects/myproject/subscriptions/orders",
          "deliveryAttempt": 5
        }
        """;

    private static TestExecutionRequest Post(
        string contentType = "application/json",
        string method = "POST"
    ) =>
        new(method, "/", null, EmptyQueryStringCollection.Instance)
        {
            Headers = new Dictionary<string, StringValues>(StringComparer.OrdinalIgnoreCase)
            {
                ["Content-Type"] = contentType,
            },
        };

    private static CloudRunTriggerRequest? Unwrap(string json)
    {
        using var payload = new TriggerPayload(Encoding.UTF8.GetBytes(json));

        return Envelope.Unwrap(Post(), payload);
    }

    [VerifyTest]
    public void TheSubscriptionsLastSegmentIsTheRoute()
    {
        var request = Unwrap(Full)!;

        Assert.Equal("QUEUE", request.Method);
        Assert.Equal("/orders", request.Path);
    }

    [VerifyTest]
    public void TheDataIsDecodedIntoTheBody()
    {
        var request = Unwrap(Full)!;

        using var reader = new StreamReader(request.Body);

        Assert.Equal("{\"id\":\"a-1\"}", reader.ReadToEnd());
    }

    [VerifyTest]
    public void AttributesBecomeHeaders()
    {
        var request = Unwrap(Full)!;

        Assert.Equal("acme", request.Headers["tenant"].ToString());
        Assert.Equal("application/json", request.ContentType);
    }

    [VerifyTest]
    public void TheMetadataGetsPrefixedHeaders()
    {
        var request = Unwrap(Full)!;

        Assert.Equal(
            "2070443601311540",
            request.Headers[PubSubPushEnvelope.MessageIdHeader].ToString()
        );
        Assert.Equal(
            "2021-02-26T19:13:55.749Z",
            request.Headers[PubSubPushEnvelope.PublishTimeHeader].ToString()
        );
        Assert.Equal(
            "customer-7",
            request.Headers[PubSubPushEnvelope.OrderingKeyHeader].ToString()
        );
        Assert.Equal(
            "projects/myproject/subscriptions/orders",
            request.Headers[PubSubPushEnvelope.SubscriptionHeader].ToString()
        );
        Assert.Equal("5", request.Headers[PubSubPushEnvelope.DeliveryAttemptHeader].ToString());
    }

    /// <summary>The names Pub/Sub itself writes on an unwrapped push with metadata, so a handler reads one name for both forms.</summary>
    [VerifyTest]
    public void TheMetadataHeadersAreTheOnesPubSubWritesOnAnUnwrappedPush()
    {
        Assert.Equal("x-goog-pubsub-message-id", PubSubPushEnvelope.MessageIdHeader);
        Assert.Equal("x-goog-pubsub-publish-time", PubSubPushEnvelope.PublishTimeHeader);
        Assert.Equal("x-goog-pubsub-ordering-key", PubSubPushEnvelope.OrderingKeyHeader);
        Assert.Equal("x-goog-pubsub-subscription-name", PubSubPushEnvelope.SubscriptionHeader);
    }

    /// <summary>An attribute cannot stand in for the metadata: the metadata is written after the attributes.</summary>
    [VerifyTest]
    public void AnAttributeNamedLikeMetadataLosesToTheMetadata()
    {
        var request = Unwrap(
            """
            {"message":{"data":"","attributes":{"x-goog-pubsub-message-id":"forged"},"messageId":"real"},
             "subscription":"projects/p/subscriptions/orders"}
            """
        )!;

        Assert.Equal("real", request.Headers[PubSubPushEnvelope.MessageIdHeader].ToString());
    }

    [VerifyTest]
    public void SnakeCaseMetadataIsReadWhenCamelCaseIsAbsent()
    {
        var request = Unwrap(
            """
            {"message":{"data":"","message_id":"snake","publish_time":"2021-02-26T19:13:55.749Z"},
             "subscription":"projects/p/subscriptions/orders"}
            """
        )!;

        Assert.Equal("snake", request.Headers[PubSubPushEnvelope.MessageIdHeader].ToString());
        Assert.Equal(
            "2021-02-26T19:13:55.749Z",
            request.Headers[PubSubPushEnvelope.PublishTimeHeader].ToString()
        );
    }

    [VerifyTest]
    public void AMessageWithoutDataHasAnEmptyBody()
    {
        var request = Unwrap(
            """{"message":{"messageId":"1"},"subscription":"projects/p/subscriptions/orders"}"""
        )!;

        Assert.Equal(0, request.Body.Length);
        Assert.False(request.Headers.ContainsKey(PubSubPushEnvelope.DeliveryAttemptHeader));
    }

    [VerifyTest]
    public void DataThatIsNotBase64IsRefused()
    {
        var failure = Assert.Throws<InvalidOperationException>(() =>
            Unwrap(
                """{"message":{"data":"not base64!"},"subscription":"projects/p/subscriptions/orders"}"""
            )
        );

        Assert.Contains("base64", failure.Message);
    }

    /// <summary>The delivery is kept, which is where a push's own headers - its authorization token - are.</summary>
    [VerifyTest]
    public void TheDeliveryIsKeptOnTheRequest()
    {
        var delivery = Post();

        using var payload = new TriggerPayload(Encoding.UTF8.GetBytes(Full));

        var request = Envelope.Unwrap(delivery, payload)!;

        Assert.Same(delivery, request.Delivery);
    }

    [VerifyTest]
    [Row("""{"subscription":"projects/p/subscriptions/orders"}""")]
    [Row("""{"message":"not an object","subscription":"projects/p/subscriptions/orders"}""")]
    [Row("""{"message":{"data":""}}""")]
    [Row("""{"message":{"data":""},"subscription":7}""")]
    [Row("""["a","push","this","is","not"]""")]
    [Row("not json at all")]
    public void AJsonPostThatIsNotAPushIsDeclined(string body)
    {
        Assert.Null(Unwrap(body));
    }

    [VerifyTest]
    [Row("POST", "application/json", true)]
    [Row("post", "application/json; charset=utf-8", true)]
    [Row("POST", "text/plain", false)]
    [Row("POST", null, false)]
    [Row("GET", "application/json", false)]
    [Row("QUEUE", "application/json", false)]
    public void OnlyAJsonPostIsRecognised(string method, string? contentType, bool recognised)
    {
        var request = new TestExecutionRequest(
            method,
            "/",
            null,
            EmptyQueryStringCollection.Instance
        )
        {
            Headers = new Dictionary<string, StringValues>(StringComparer.OrdinalIgnoreCase),
        };

        if (contentType != null)
        {
            request.Headers["Content-Type"] = contentType;
        }

        Assert.Equal(recognised, Envelope.Recognises(request));
    }

    [VerifyTest]
    [Row("projects/p/subscriptions/orders", "orders")]
    [Row("orders", "orders")]
    [Row("", "")]
    public void TheSubscriptionNameIsItsLastSegment(string subscription, string name)
    {
        Assert.Equal(name, PubSubPushEnvelope.SubscriptionName(subscription));
    }
}
