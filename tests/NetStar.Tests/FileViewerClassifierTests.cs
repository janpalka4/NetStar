using NetStar.Core.Editor;
using Xunit;

namespace NetStar.Tests;

public sealed class FileViewerClassifierTests
{
    [Theory]
    [InlineData("/tmp/logo.png", FileViewerKind.Image)]
    [InlineData("/tmp/photo.JPG", FileViewerKind.Image)]
    [InlineData("/tmp/icon.webp", FileViewerKind.Image)]
    [InlineData("/tmp/lib.dll", FileViewerKind.Binary)]
    [InlineData("/tmp/app.exe", FileViewerKind.Binary)]
    [InlineData("/tmp/symbols.pdb", FileViewerKind.Binary)]
    [InlineData("/tmp/pkg.nupkg", FileViewerKind.Binary)]
    public void Classify_DetectsKnownExtensions(string path, FileViewerKind expected)
    {
        Assert.Equal(expected, FileViewerClassifier.Classify(path));
    }

    [Fact]
    public void Classify_DetectsNullByteInUnknownExtensionAsBinary()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"netstar_bin_{Guid.NewGuid():N}.custom");
        try
        {
            File.WriteAllBytes(tempFile, [0x48, 0x65, 0x00, 0x6C, 0x6F]);
            Assert.Equal(FileViewerKind.Binary, FileViewerClassifier.Classify(tempFile));
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void FormatFileSize_FormatsReadableUnits()
    {
        Assert.Equal("512 B", FileViewerClassifier.FormatFileSize(512));
        Assert.Equal("2.0 KB", FileViewerClassifier.FormatFileSize(2048));
        Assert.Equal("1.50 MB", FileViewerClassifier.FormatFileSize(1572864));
    }
}
