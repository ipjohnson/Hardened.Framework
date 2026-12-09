using Microsoft.AspNetCore.Http;
using Xunit;

namespace Hardened.Web.AspNetCore.Runtime.Tests;

/// <summary>
/// The status the server put on a request it refused while the pipeline read the body.
/// </summary>
public class BadHttpRequestStatusReaderTests
{
    private static readonly BadHttpRequestStatusReader Reader = new();

    [VerifyTest]
    [Row(413)]
    [Row(400)]
    public void TheServersRefusalCarriesItsStatus(int status)
    {
        Assert.Equal(status, Reader.StatusOf(new BadHttpRequestException("refused", status)));
    }

    [VerifyTest]
    public void AnyOtherExceptionIsNotRead()
    {
        Assert.Null(Reader.StatusOf(new InvalidOperationException("broken")));
    }
}
