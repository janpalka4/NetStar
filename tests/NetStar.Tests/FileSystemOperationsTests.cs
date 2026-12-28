using NetStar.Core.Explorer;
using Xunit;

namespace NetStar.Tests;

public sealed class FileSystemOperationsTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"netstar-fsops-{Guid.NewGuid():N}");

    public FileSystemOperationsTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void CreateRenameDelete_FileAndDirectory_WorkAsExpected()
    {
        var dir = FileSystemOperations.CreateDirectory(_tempRoot, "SubFolder");
        Assert.True(Directory.Exists(dir));

        var file = FileSystemOperations.CreateFile(dir, "hello.txt");
        Assert.True(File.Exists(file));

        var renamedFile = FileSystemOperations.Rename(file, "world.txt");
        Assert.False(File.Exists(file));
        Assert.True(File.Exists(renamedFile));

        var renamedDir = FileSystemOperations.Rename(dir, "RenamedFolder");
        Assert.False(Directory.Exists(dir));
        Assert.True(Directory.Exists(renamedDir));
        Assert.True(File.Exists(Path.Combine(renamedDir, "world.txt")));

        FileSystemOperations.Delete(renamedDir);
        Assert.False(Directory.Exists(renamedDir));
    }

    [Fact]
    public void CopyOrMove_HandlesDuplicateCopyName_AndMove()
    {
        var targetDir = FileSystemOperations.CreateDirectory(_tempRoot, "Target");
        var sourceFile = FileSystemOperations.CreateFile(_tempRoot, "note.md");
        File.WriteAllText(sourceFile, "hello");

        var firstCopy = FileSystemOperations.CopyOrMove(sourceFile, targetDir, move: false);
        var secondCopy = FileSystemOperations.CopyOrMove(sourceFile, targetDir, move: false);

        Assert.True(File.Exists(firstCopy));
        Assert.True(File.Exists(secondCopy));
        Assert.NotEqual(firstCopy, secondCopy);
        Assert.Contains("(1)", Path.GetFileName(secondCopy));

        var moveTarget = FileSystemOperations.CreateDirectory(_tempRoot, "MoveTarget");
        var moved = FileSystemOperations.CopyOrMove(sourceFile, moveTarget, move: true);
        Assert.False(File.Exists(sourceFile));
        Assert.True(File.Exists(moved));
    }

    [Fact]
    public void GetProperties_ComputesFolderStatsAndFileSize()
    {
        var dir = FileSystemOperations.CreateDirectory(_tempRoot, "StatsDir");
        var nested = FileSystemOperations.CreateDirectory(dir, "Nested");
        var file = FileSystemOperations.CreateFile(nested, "data.bin");
        File.WriteAllBytes(file, new byte[2048]);

        var dirProps = FileSystemOperations.GetProperties(dir);
        Assert.True(dirProps.IsDirectory);
        Assert.Equal(1, dirProps.FileCount);
        Assert.Equal(1, dirProps.DirectoryCount);
        Assert.Equal(2048, dirProps.SizeBytes);

        var fileProps = FileSystemOperations.GetProperties(file);
        Assert.False(fileProps.IsDirectory);
        Assert.Equal(2048, fileProps.SizeBytes);
        Assert.Equal("2 KB", FileSystemOperations.FormatSize(fileProps.SizeBytes));
    }

    [Fact]
    public void CopyOrMove_ThrowsWhenCopyingFolderIntoItself()
    {
        var dir = FileSystemOperations.CreateDirectory(_tempRoot, "Parent");
        var child = FileSystemOperations.CreateDirectory(dir, "Child");

        Assert.Throws<IOException>(() => FileSystemOperations.CopyOrMove(dir, child, move: false));
    }

    [Fact]
    public void TryRemapPath_RemapsExactFileAndDirectoryDescendantsOnly()
    {
        var oldFile = Path.Combine(_tempRoot, "TestData");
        var newFile = Path.Combine(_tempRoot, "TestData.cs");
        var sibling = Path.Combine(_tempRoot, "TestData2");

        Assert.True(FileSystemOperations.TryRemapPath(oldFile, oldFile, newFile, out var remappedFile));
        Assert.Equal(Path.GetFullPath(newFile), remappedFile);

        Assert.False(FileSystemOperations.TryRemapPath(sibling, oldFile, newFile, out _));

        var oldDir = Path.Combine(_tempRoot, "OldDir");
        var newDir = Path.Combine(_tempRoot, "NewDir");
        var nestedFile = Path.Combine(oldDir, "Sub", "Item.cs");

        Assert.True(FileSystemOperations.TryRemapPath(nestedFile, oldDir, newDir, out var remappedNested));
        Assert.Equal(Path.GetFullPath(Path.Combine(newDir, "Sub", "Item.cs")), remappedNested);

        var siblingDirFile = Path.Combine(_tempRoot, "OldDir2", "Item.cs");
        Assert.False(FileSystemOperations.TryRemapPath(siblingDirFile, oldDir, newDir, out _));
    }
}
