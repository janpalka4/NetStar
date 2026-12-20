using NetStar.Core.Editor;
using Xunit;

namespace NetStar.Tests;

public sealed class TextDocumentTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"netstar-doc-tests-{Guid.NewGuid():N}");

    public TextDocumentTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void Edits_IncrementVersion_UpdateDirty_AndSupportUndoRedo()
    {
        var doc = new TextDocument("hello", "test.cs");
        var initialVersion = doc.Version;
        Assert.Equal("csharp", doc.LanguageId);
        Assert.False(doc.IsDirty);

        doc.Insert(5, " world");
        Assert.Equal("hello world", doc.GetText());
        Assert.True(doc.IsDirty);
        Assert.True(doc.Version > initialVersion);

        Assert.True(doc.Undo(out var undoCaret));
        Assert.Equal("hello", doc.GetText());
        Assert.Equal(5, undoCaret);

        Assert.True(doc.Redo(out var redoCaret));
        Assert.Equal("hello world", doc.GetText());
        Assert.Equal(11, redoCaret);
    }

    [Fact]
    public async Task SaveAndLoadAsync_RoundTripContent()
    {
        var path = Path.Combine(_tempDir, "sample.txt");
        var doc = new TextDocument("first line\nsecond line");

        await doc.SaveAsync(path);
        Assert.False(doc.IsDirty);

        var loaded = await TextDocument.LoadFromFileAsync(path);
        Assert.Equal("first line\nsecond line", loaded.GetText());
        Assert.Equal(2, loaded.LineCount);
        Assert.Equal("plaintext", loaded.LanguageId);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
