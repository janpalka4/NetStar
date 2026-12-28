using System.Text;
using NetStar.Sdk;

namespace NetStar.Core.Editor;

public sealed record TextDocumentChangedEventArgs(
    int Version,
    int Offset,
    int RemovedLength,
    int InsertedLength);

public sealed record TextDocumentMetadataChangedEventArgs(
    string OldFilePath,
    string NewFilePath,
    string OldLanguageId,
    string NewLanguageId);

public sealed class TextDocument : IDocument
{
    private const int MaxUndoEntries = 500;

    private readonly record struct UndoEdit(int Offset, string RemovedText, string InsertedText, int GroupId = 0);

    private readonly PieceTable _buffer;
    private readonly Stack<UndoEdit> _undoStack = new();
    private readonly Stack<UndoEdit> _redoStack = new();
    private int _nextUndoGroupId = 1;
    private int _activeUndoGroupId;

    public void BeginUndoGroup()
    {
        if (_activeUndoGroupId == 0)
        {
            _activeUndoGroupId = _nextUndoGroupId++;
        }
    }

    public void EndUndoGroup()
    {
        _activeUndoGroupId = 0;
    }

    private int _version;
    private int _savedVersion;

    public string Id { get; }
    public string FilePath { get; private set; }
    public string DisplayName => string.IsNullOrEmpty(FilePath) ? "Bez názvu" : Path.GetFileName(FilePath);

    public void SetFilePath(string filePath)
    {
        ApplyFilePath(filePath ?? string.Empty);
    }

    private void ApplyFilePath(string filePath)
    {
        var oldPath = FilePath;
        var oldLanguageId = LanguageId;
        var newPath = filePath ?? string.Empty;
        var newLanguageId = DetectLanguageId(newPath, GetText(0, Math.Min(Length, 2048)));

        FilePath = newPath;
        LanguageId = newLanguageId;

        if (!string.Equals(oldPath, newPath, StringComparison.Ordinal) ||
            !string.Equals(oldLanguageId, newLanguageId, StringComparison.Ordinal))
        {
            FilePathChanged?.Invoke(
                this,
                new TextDocumentMetadataChangedEventArgs(oldPath, newPath, oldLanguageId, newLanguageId));
        }
    }
    public string LanguageId { get; set; }
    public int Version => _version;
    public int Length => _buffer.Length;
    public int LineCount => _buffer.LineCount;
    public bool IsDirty => _version != _savedVersion;
    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public string LineEnding { get; }

    public event EventHandler<TextDocumentChangedEventArgs>? ContentChanged;
    public event EventHandler<TextDocumentMetadataChangedEventArgs>? FilePathChanged;

    public TextDocument(
        string? initialText = null,
        string? filePath = null,
        string? languageId = null,
        string? id = null)
    {
        Id = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id;
        FilePath = filePath ?? string.Empty;
        LanguageId = languageId ?? DetectLanguageId(FilePath, initialText);
        _buffer = new PieceTable(initialText);
        LineEnding = DetectLineEnding(initialText);
        _version = 1;
        _savedVersion = 1;
    }

    public static async Task<TextDocument> LoadFromFileAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        var content = await File.ReadAllTextAsync(filePath, Encoding.UTF8, cancellationToken);
        return new TextDocument(content, filePath);
    }

    public async Task SaveAsync(string? targetPath = null, CancellationToken cancellationToken = default)
    {
        var path = string.IsNullOrWhiteSpace(targetPath) ? FilePath : targetPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException("Cesta k souboru není nastavena.");
        }

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllTextAsync(path, GetText(), Encoding.UTF8, cancellationToken);
        _savedVersion = _version;
        ApplyFilePath(path);
    }

    public string GetText() => _buffer.GetText();

    public string GetText(int start, int length) => _buffer.GetText(start, length);

    public string GetLine(int lineIndex) => _buffer.GetLine(lineIndex);

    public int GetLineStartOffset(int lineIndex) => _buffer.GetLineStartOffset(lineIndex);

    public int GetLineLength(int lineIndex) => _buffer.GetLineLength(lineIndex);

    public int GetLineFromOffset(int offset) => _buffer.GetLineFromOffset(offset);

    public (int Line, int Column) GetPosition(int offset) => _buffer.GetPosition(offset);

    public int GetOffset(int line, int column) => _buffer.GetOffset(line, column);

    public void Insert(int offset, string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        _buffer.Insert(offset, text);
        PushUndo(new UndoEdit(offset, string.Empty, text));
        _redoStack.Clear();
        BumpVersion(offset, 0, text.Length);
    }

    public string Delete(int offset, int length)
    {
        if (length <= 0)
        {
            return string.Empty;
        }

        var removed = _buffer.Delete(offset, length);
        PushUndo(new UndoEdit(offset, removed, string.Empty));
        _redoStack.Clear();
        BumpVersion(offset, removed.Length, 0);
        return removed;
    }

    public string Replace(int offset, int length, string text)
    {
        var removed = _buffer.Replace(offset, length, text);
        if (removed.Length == 0 && text.Length == 0)
        {
            return string.Empty;
        }

        PushUndo(new UndoEdit(offset, removed, text));
        _redoStack.Clear();
        BumpVersion(offset, removed.Length, text.Length);
        return removed;
    }

    public bool Undo(out int caretOffset)
    {
        if (_undoStack.Count == 0)
        {
            caretOffset = 0;
            return false;
        }

        var first = _undoStack.Pop();
        var groupId = first.GroupId;
        _buffer.Replace(first.Offset, first.InsertedText.Length, first.RemovedText);
        _redoStack.Push(first);
        caretOffset = first.Offset + first.RemovedText.Length;
        BumpVersion(first.Offset, first.InsertedText.Length, first.RemovedText.Length);

        while (groupId > 0 && _undoStack.Count > 0 && _undoStack.Peek().GroupId == groupId)
        {
            var next = _undoStack.Pop();
            _buffer.Replace(next.Offset, next.InsertedText.Length, next.RemovedText);
            _redoStack.Push(next);
            caretOffset = next.Offset + next.RemovedText.Length;
            BumpVersion(next.Offset, next.InsertedText.Length, next.RemovedText.Length);
        }

        return true;
    }

    public bool Redo(out int caretOffset)
    {
        if (_redoStack.Count == 0)
        {
            caretOffset = 0;
            return false;
        }

        var first = _redoStack.Pop();
        var groupId = first.GroupId;
        _buffer.Replace(first.Offset, first.RemovedText.Length, first.InsertedText);
        _undoStack.Push(first);
        caretOffset = first.Offset + first.InsertedText.Length;
        BumpVersion(first.Offset, first.RemovedText.Length, first.InsertedText.Length);

        while (groupId > 0 && _redoStack.Count > 0 && _redoStack.Peek().GroupId == groupId)
        {
            var next = _redoStack.Pop();
            _buffer.Replace(next.Offset, next.RemovedText.Length, next.InsertedText);
            _undoStack.Push(next);
            caretOffset = next.Offset + next.InsertedText.Length;
            BumpVersion(next.Offset, next.RemovedText.Length, next.InsertedText.Length);
        }

        return true;
    }

    public void MarkSaved()
    {
        _savedVersion = _version;
    }

    public void ReloadContent(string newText)
    {
        var text = newText ?? string.Empty;
        var oldLength = _buffer.Length;
        _buffer.Replace(0, oldLength, text);
        _undoStack.Clear();
        _redoStack.Clear();
        _version++;
        _savedVersion = _version;
        LanguageId = DetectLanguageId(FilePath, text.Length > 2048 ? text[..2048] : text);
        ContentChanged?.Invoke(this, new TextDocumentChangedEventArgs(_version, 0, oldLength, text.Length));
    }

    public async Task ReloadFromFileAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(FilePath) || !File.Exists(FilePath))
        {
            return;
        }

        var content = await File.ReadAllTextAsync(FilePath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        ReloadContent(content);
    }

    private void PushUndo(UndoEdit edit)
    {
        if (_undoStack.Count >= MaxUndoEntries)
        {
            // Jednoduché omezení paměti historie.
            var items = _undoStack.ToArray();
            _undoStack.Clear();
            for (var i = Math.Min(items.Length - 2, MaxUndoEntries - 2); i >= 0; i--)
            {
                _undoStack.Push(items[i]);
            }
        }

        _undoStack.Push(_activeUndoGroupId > 0 ? edit with { GroupId = _activeUndoGroupId } : edit);
    }

    private void BumpVersion(int offset, int removedLength, int insertedLength)
    {
        _version++;
        ContentChanged?.Invoke(this, new TextDocumentChangedEventArgs(_version, offset, removedLength, insertedLength));
    }

    public static string DetectLanguageId(string? filePath) =>
        FileFormatDetector.DetectFormat(filePath, null);

    public static string DetectLanguageId(string? filePath, string? contentSample) =>
        FileFormatDetector.DetectFormat(filePath, contentSample);

    private static string DetectLineEnding(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "\n";
        }

        var idx = text.IndexOf('\n');
        if (idx > 0 && text[idx - 1] == '\r')
        {
            return "\r\n";
        }

        return "\n";
    }
}
