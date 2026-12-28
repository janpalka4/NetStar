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

    [Fact]
    public void ReloadContent_ReplacesText_ClearsDirtyAndUndoHistory_AndFiresEvent()
    {
        var doc = new TextDocument("initial", "sample.cs");
        doc.Insert(7, " edit");
        Assert.True(doc.IsDirty);
        Assert.True(doc.CanUndo);

        TextDocumentChangedEventArgs? lastArgs = null;
        doc.ContentChanged += (_, args) => lastArgs = args;

        doc.ReloadContent("external content");

        Assert.Equal("external content", doc.GetText());
        Assert.False(doc.IsDirty);
        Assert.False(doc.CanUndo);
        Assert.False(doc.CanRedo);
        Assert.NotNull(lastArgs);
        Assert.Equal(0, lastArgs.Offset);
        Assert.Equal(12, lastArgs.RemovedLength);
        Assert.Equal("external content".Length, lastArgs.InsertedLength);
    }

    [Fact]
    public async Task ReloadFromFileAsync_LoadsLatestDiskContent()
    {
        var path = Path.Combine(_tempDir, "reload.cs");
        await File.WriteAllTextAsync(path, "class Original {}");

        var doc = await TextDocument.LoadFromFileAsync(path);
        doc.Insert(0, "// local dirty edit\n");
        Assert.True(doc.IsDirty);

        await File.WriteAllTextAsync(path, "class UpdatedFromDisk {}");
        await doc.ReloadFromFileAsync();

        Assert.Equal("class UpdatedFromDisk {}", doc.GetText());
        Assert.False(doc.IsDirty);
    }

    [Fact]
    public async Task SetFilePath_AfterRename_UpdatesDisplayNameLanguageIdRaisesEventAndSavesToNewPath()
    {
        var oldPath = Path.Combine(_tempDir, "TestData");
        var newPath = Path.Combine(_tempDir, "TestData.cs");
        await File.WriteAllTextAsync(oldPath, "public class TestData {}");

        var doc = await TextDocument.LoadFromFileAsync(oldPath);
        Assert.Equal("TestData", doc.DisplayName);
        Assert.Equal("plaintext", doc.LanguageId);

        TextDocumentMetadataChangedEventArgs? captured = null;
        doc.FilePathChanged += (_, args) => captured = args;

        File.Move(oldPath, newPath);
        doc.Insert(doc.Length, "\n// updated");
        doc.SetFilePath(newPath);

        Assert.Equal(newPath, doc.FilePath);
        Assert.Equal("TestData.cs", doc.DisplayName);
        Assert.Equal("csharp", doc.LanguageId);
        Assert.True(doc.IsDirty);
        Assert.NotNull(captured);
        Assert.Equal(oldPath, captured.OldFilePath);
        Assert.Equal(newPath, captured.NewFilePath);
        Assert.Equal("plaintext", captured.OldLanguageId);
        Assert.Equal("csharp", captured.NewLanguageId);

        await doc.SaveAsync();

        Assert.False(File.Exists(oldPath));
        Assert.True(File.Exists(newPath));
        Assert.Equal("public class TestData {}\n// updated", await File.ReadAllTextAsync(newPath));
        Assert.False(doc.IsDirty);
    }

    [Fact]
    public async Task SaveAsync_WithNewTargetPath_RaisesFilePathChangedAndUpdatesLanguageId()
    {
        var newPath = Path.Combine(_tempDir, "SavedAs.cs");
        var doc = new TextDocument("class SavedAs {}");
        Assert.Equal("plaintext", doc.LanguageId);

        TextDocumentMetadataChangedEventArgs? captured = null;
        doc.FilePathChanged += (_, args) => captured = args;

        await doc.SaveAsync(newPath);

        Assert.NotNull(captured);
        Assert.Equal(string.Empty, captured.OldFilePath);
        Assert.Equal(newPath, captured.NewFilePath);
        Assert.Equal("plaintext", captured.OldLanguageId);
        Assert.Equal("csharp", captured.NewLanguageId);
        Assert.Equal("csharp", doc.LanguageId);
        Assert.Equal("SavedAs.cs", doc.DisplayName);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
