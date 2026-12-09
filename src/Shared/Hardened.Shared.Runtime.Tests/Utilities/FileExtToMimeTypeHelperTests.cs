using Hardened.Shared.Runtime.Utilities;
using Xunit;

namespace Hardened.Shared.Runtime.Tests.Utilities;

public class FileExtToMimeTypeHelperTests
{
    private readonly FileExtToMimeTypeHelper _helper = new();

    [VerifyTest]
    [Row("css", "text/css", false)]
    [Row("js", "text/javascript", false)]
    [Row("json", "application/json", false)]
    [Row("html", "text/html", false)]
    [Row("png", "image/png", true)]
    [Row("jpg", "image/jpeg", true)]
    [Row("pdf", "application/pdf", true)]
    [Row("docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", true)]
    [Row("pptx", "application/vnd.openxmlformats-officedocument.presentationml.presentation", true)]
    [Row("xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", true)]
    [Row("zip", "application/zip", true)]
    public void ReturnsCorrectMimeType_ForKnownExtensions(
        string ext,
        string expectedMime,
        bool expectedBinary
    )
    {
        var (mimeType, isBinary) = _helper.GetMimeTypeInfo(ext);

        Assert.Equal(expectedMime, mimeType);
        Assert.Equal(expectedBinary, isBinary);
    }

    [VerifyTest]
    [Row("css", false)]
    [Row("js", false)]
    [Row("json", false)]
    [Row("html", false)]
    [Row("xml", false)]
    [Row("png", true)]
    [Row("jpg", true)]
    [Row("pdf", true)]
    [Row("zip", true)]
    [Row("gif", true)]
    public void ReturnsCorrectIsBinaryFlag(string ext, bool expectedBinary)
    {
        var (_, isBinary) = _helper.GetMimeTypeInfo(ext);

        Assert.Equal(expectedBinary, isBinary);
    }

    [VerifyTest]
    public void ReturnsDefault_ForUnknownExtension()
    {
        var (mimeType, isBinary) = _helper.GetMimeTypeInfo("xyz");

        Assert.Equal("application/bin", mimeType);
        Assert.True(isBinary);
    }

    [VerifyTest]
    [Row(".css", "text/css")]
    [Row("css", "text/css")]
    [Row(".json", "application/json")]
    [Row("json", "application/json")]
    public void HandlesExtensions_WithAndWithoutLeadingDot(string ext, string expectedMime)
    {
        var (mimeType, _) = _helper.GetMimeTypeInfo(ext);

        Assert.Equal(expectedMime, mimeType);
    }

    [VerifyTest]
    [Row("CSS")]
    [Row("Css")]
    [Row("cSs")]
    public void IsCaseInsensitive(string ext)
    {
        var (mimeType, _) = _helper.GetMimeTypeInfo(ext);

        Assert.Equal("text/css", mimeType);
    }
}
