using Hardened.Web.Runtime.Responses;
using Xunit;

namespace Hardened.Web.Testing.Tests;

/// <summary>
/// These assertions are what consumers of Hardened.Web.Testing rely on to decide whether
/// their own tests pass, so each one is checked in both directions: it must accept the
/// status codes it documents and reject the ones it does not.
/// </summary>
public class WebAssertThatTests
{
    private static IWebAssertThat AssertFor(int status) =>
        new TestWebResponse(new FakeExecutionResponse(status)).Assert;

    [VerifyTest]
    [Row(200)]
    [Row(201)]
    [Row(204)]
    [Row(299)]
    public void OkAcceptsSuccessRange(int status)
    {
        AssertFor(status).Ok();
    }

    [VerifyTest]
    [Row(199)]
    [Row(300)]
    [Row(400)]
    [Row(404)]
    [Row(500)]
    public void OkRejectsOutsideSuccessRange(int status)
    {
        Assert.Throws<WebAssertionException>(() => AssertFor(status).Ok());
    }

    [VerifyTest]
    public void NotFoundAccepts404()
    {
        AssertFor(404).NotFound();
    }

    [VerifyTest]
    [Row(200)]
    [Row(400)]
    [Row(403)]
    [Row(500)]
    public void NotFoundRejectsOtherStatuses(int status)
    {
        Assert.Throws<WebAssertionException>(() => AssertFor(status).NotFound());
    }

    [VerifyTest]
    public void BadRequestAccepts400()
    {
        AssertFor(400).BadRequest();
    }

    [VerifyTest]
    [Row(200)]
    [Row(401)]
    [Row(404)]
    public void BadRequestRejectsOtherStatuses(int status)
    {
        Assert.Throws<WebAssertionException>(() => AssertFor(status).BadRequest());
    }

    [VerifyTest]
    public void UnauthorizedAccepts401()
    {
        AssertFor(401).Unauthorized();
    }

    [VerifyTest]
    [Row(200)]
    [Row(400)]
    [Row(403)]
    public void UnauthorizedRejectsOtherStatuses(int status)
    {
        Assert.Throws<WebAssertionException>(() => AssertFor(status).Unauthorized());
    }

    [VerifyTest]
    public void ForbiddenAccepts403()
    {
        AssertFor(403).Forbidden();
    }

    [VerifyTest]
    [Row(200)]
    [Row(401)]
    [Row(404)]
    public void ForbiddenRejectsOtherStatuses(int status)
    {
        Assert.Throws<WebAssertionException>(() => AssertFor(status).Forbidden());
    }

    /// <summary>
    /// Unauthorized (401) and Forbidden (403) are easy to transpose. If they were swapped
    /// the individual assertions above would still pass, so pin the pairing explicitly.
    /// </summary>
    [VerifyTest]
    public void UnauthorizedAndForbiddenAreNotInterchangeable()
    {
        Assert.Throws<WebAssertionException>(() => AssertFor(401).Forbidden());
        Assert.Throws<WebAssertionException>(() => AssertFor(403).Unauthorized());
    }
}
