namespace Hardened.Aws.Lambda.Testing;

/// <summary>
/// The front door whose payload format 2.0 event <c>[LambdaWebTesting]</c> sends.
/// </summary>
/// <remarks>
/// The two send the same event shape and disagree about the path in it, so a test of a token that
/// holds an escape answers differently through each.
/// </remarks>
public enum LambdaFrontDoor
{
    /// <summary>
    /// An API Gateway HTTP API. <c>rawPath</c> arrives decoded by API Gateway, and a client's
    /// <c>%2F</c> is a <c>/</c>.
    /// </summary>
    HttpApi,

    /// <summary>
    /// A function URL. <c>rawPath</c> arrives as the client wrote it, under a
    /// <c>.lambda-url.&lt;region&gt;.on.aws</c> host.
    /// </summary>
    FunctionUrl,
}
