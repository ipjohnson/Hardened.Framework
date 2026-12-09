using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Hardened.Aws.DynamoDbClient.Testing;
using Xunit;

namespace Hardened.Aws.DynamoDbClient.Tests;

/// <summary>
/// The container is the whole value of the Testing package, and until now it was only exercised
/// incidentally, by another repository's data tests.
///
/// <para>
/// Every test here goes through <see cref="LocalDynamoDb"/> alone — no service collection, no
/// module, no attribute — which is also the claim the class makes about itself: that a project
/// wiring its clients some other way can still use it.
/// </para>
///
/// <para>
/// The tests share the containers, so they run one at a time rather than racing to start them.
/// </para>
/// </summary>
[SkipWhen<NoDockerDaemon>]
[Fixture<LocalDynamoDbLifetime>]
[ScheduleGroup("local-dynamodb", MaxParallel = 1)]
public class LocalDynamoDbTests
{
    /// <summary>A real tag rather than <c>latest</c>, so the container is a different one.</summary>
    private const string PinnedImage = "amazon/dynamodb-local:3.3.1";

    [VerifyTest]
    public void TheContainerStartsOnceAndKeepsItsEndpoint()
    {
        var first = LocalDynamoDb.Endpoint;
        var second = LocalDynamoDb.Endpoint;

        Assert.StartsWith("http://", first);
        Assert.Equal(first, second);
    }

    /// <summary>
    /// The point of a container rather than a fake: the assertion is about what DynamoDB did with
    /// the item, not about what a mock was told.
    /// </summary>
    [VerifyTest]
    public async Task AnItemRoundTripsThroughARealTable()
    {
        using var client = LocalDynamoDb.CreateClient();

        await CreateTable(client, "round-trip");

        await client.PutItemAsync(
            "round-trip",
            new Dictionary<string, AttributeValue>
            {
                ["id"] = new("the-key"),
                ["value"] = new("kept"),
            }
        );

        var response = await client.GetItemAsync(
            "round-trip",
            new Dictionary<string, AttributeValue> { ["id"] = new("the-key") }
        );

        Assert.Equal("kept", response.Item["value"].S);
    }

    /// <summary>
    /// The image used to be a mutable static, so a suite could only ever have one and which one
    /// depended on what ran first. Two named images now mean two containers.
    /// </summary>
    [VerifyTest]
    public void DifferentImagesGetDifferentContainers()
    {
        var byDefault = LocalDynamoDb.EndpointFor(LocalDynamoDb.DefaultImage);
        var pinned = LocalDynamoDb.EndpointFor(PinnedImage);

        Assert.NotEqual(byDefault, pinned);
    }

    /// <summary>A pinned image is a working DynamoDB, not just a second endpoint.</summary>
    [VerifyTest]
    public async Task APinnedImageServesRequestsToo()
    {
        using var client = LocalDynamoDb.CreateClient(PinnedImage);

        await CreateTable(client, "pinned");

        var tables = await client.ListTablesAsync();

        Assert.Contains("pinned", tables.TableNames);
    }

    private static Task CreateTable(IAmazonDynamoDB client, string name) =>
        client.CreateTableAsync(
            new CreateTableRequest
            {
                TableName = name,
                KeySchema = [new KeySchemaElement("id", KeyType.HASH)],
                AttributeDefinitions = [new AttributeDefinition("id", ScalarAttributeType.S)],

                // DynamoDB Local ignores throughput, but the API still requires it unless the table is
                // on-demand, and provisioned works on every version worth testing against.
                ProvisionedThroughput = new ProvisionedThroughput(1, 1),
            }
        );
}

/// <summary>
/// Stops the containers when the class is finished with them. Testcontainers' Ryuk would reap them
/// at the end of the run regardless. Ending them here makes the lifetime something the suite states
/// rather than something a sidecar decides.
/// </summary>
public sealed class LocalDynamoDbLifetime : ITestFixture<LocalDynamoDbLifetime>
{
    public static ValueTask<LocalDynamoDbLifetime> StartAsync(TestFixtureContext context) =>
        ValueTask.FromResult(new LocalDynamoDbLifetime());

    public ValueTask DisposeAsync()
    {
        LocalDynamoDb.StopAll();

        return ValueTask.CompletedTask;
    }
}
