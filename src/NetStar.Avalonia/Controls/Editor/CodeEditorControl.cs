using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using NetStar.Avalonia.Controls.Debug;
using NetStar.Core.Debug;
using NetStar.Core.Editor;
using NetStar.Core.Settings;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Editor;

/// <summary>
/// Vlastní virtualizovaný textový editor vykreslovaný přímo přes DrawingContext (bez AvaloniaEdit).
/// V jádru vykresluje čistý text s čísly řádků, kurzorem a výběrem; zároveň poskytuje
/// připravené vrstvy pro syntax highlighting, diagnostiku, auto-completion a hover tipy z pluginů.
/// </summary>
public enum CodeLensAction
{
    Implementations,
    References
}

public sealed record CodeLensItem(
    int Line,
    int Column,
    string Label,
    int TargetOffset,
    CodeLensAction Action = CodeLensAction.Implementations);

public sealed class CodeEditorControl : Control
{
    private const double BreakpointColumnWidth = 18;
    private const double GutterPaddingLeft = 6;
    private const double GutterPaddingRight = 12;
    private const double TextPaddingLeft = 10;
    private const int SpacesPerTab = 4;

    private TextDocument? _document;
    private IThemeService? _themeService;
    private UiSettingsService? _uiSettings;
    private DebugService? _debugService;
    private DebugDataTipPopup? _dataTipPopup;
    private DispatcherTimer? _dataTipTimer;
    private CancellationTokenSource? _dataTipCts;
    private string? _pendingDataTipExpr;
    private Point _pendingDataTipPoint;

    private Typeface _typeface = new(FontFamily.Default);
    private double _fontSize = UiSettingsService.DefaultEditorFontSize;
    private double _lineHeight = 20;
    private double _charWidth = 8;

    private int _caretOffset;
    private int _selectionAnchor = -1;
    private bool _isDraggingSelection;

    private double _verticalOffset;
    private double _horizontalOffset;

    private static string? _internalClipboardText;
    private static string? _systemClipboardSnapshot;
    private static bool _preferInternalClipboard;
    private readonly DispatcherTimer _caretBlinkTimer;
    private bool _caretVisible = true;

    // Budoucí vrstvy plněné pluginy (v jádru zatím prázdné).
    private IReadOnlyList<HighlightSpan> _highlightSpans = [];
    private IReadOnlyList<InlayHint> _inlayHints = [];
    private IReadOnlyList<DiagnosticItem> _diagnostics = [];
    private readonly List<CodeLensItem> _codeLensItems = [];
    private readonly HashSet<int> _codeLensLines = [];
    private readonly List<(Rect Bounds, CodeLensItem Item, int Index)> _codeLensHitTargets = [];
    private int _hoveredCodeLensIndex = -1;

    private double CodeLensHeight => Math.Max(15, Math.Ceiling(_fontSize * 1.15));

    private double GetLineTopY(int lineIndex)
    {
        if (lineIndex <= 0)
        {
            return _codeLensLines.Contains(0) ? CodeLensHeight : 0;
        }

        if (_codeLensLines.Count == 0 && _foldedStartLines.Count == 0)
        {
            return lineIndex * _lineHeight;
        }

        var y = 0.0;
        for (var i = 0; i < lineIndex; i++)
        {
            if (IsLineHiddenByFold(i))
            {
                continue;
            }

            if (_codeLensLines.Contains(i))
            {
                y += CodeLensHeight;
            }

            y += _lineHeight;
        }

        if (_codeLensLines.Contains(lineIndex) && !IsLineHiddenByFold(lineIndex))
        {
            y += CodeLensHeight;
        }

        return y;
    }

    private int GetLineIndexFromDocumentY(double docY)
    {
        if (_document is null || _document.LineCount <= 0)
        {
            return 0;
        }

        if (docY <= 0)
        {
            return 0;
        }

        if (_codeLensLines.Count == 0 && _foldedStartLines.Count == 0)
        {
            return Math.Clamp((int)Math.Floor(docY / _lineHeight), 0, _document.LineCount - 1);
        }

        var y = 0.0;
        var count = _document.LineCount;
        for (var line = 0; line < count; line++)
        {
            if (IsLineHiddenByFold(line))
            {
                continue;
            }

            if (_codeLensLines.Contains(line))
            {
                y += CodeLensHeight;
            }

            y += _lineHeight;
            if (docY < y)
            {
                return line;
            }
        }

        return count - 1;
    }
    private IReadOnlyList<CompletionItem> _completionItems = [];
    private string? _hoverTipText;
    private Point _hoverTipPosition;
    private SignatureHelpResult? _signatureHelp;
    private int _activeSignatureOverloadIndex;
    private IReadOnlyList<CodeActionItem> _codeActions = [];
    private int _selectedCodeActionIndex;
    private int _selectedCompletionIndex;
    private int _completionScrollOffset;
    private Rect _completionPopupRect;

    // Cache štětců / per podle aktivního motivu.
    private bool _showWhitespace;
    private bool _insertSpaces = true;
    private bool _wordWrap;
    private bool _isDraggingHorizontalScrollbar;
    private double _hScrollDragStartX;
    private double _hScrollDragStartOffset;
    private Rect _hScrollTrackRect;
    private Rect _hScrollThumbRect;
    public Func<TextDocument, int, SnippetExpansion?>? SnippetExpander { get; set; }
    private Rect _lightbulbHitRect;
    private readonly Dictionary<int, LineChangeKind> _gitLineChanges = [];
    private List<(int Start, int Length)> _activeTabStops = [];
    private int _activeTabStopIndex = -1;
    private readonly MultiCursorState _multiCursor = new();
    private readonly Dictionary<int, FoldingRegion> _foldRegionsByLine = [];
    private readonly HashSet<int> _foldedStartLines = [];
    private readonly List<(Rect Bounds, int StartLine)> _foldHitTargets = [];
    private readonly List<(Rect Bounds, string TestName)> _testHitTargets = [];
    private int _blameLine = -1;
    private string? _blameGhostText;
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    public event EventHandler? ExpandSelectionRequested;
    public event EventHandler? ShrinkSelectionRequested;
    public event EventHandler<string>? TestRunRequested;

    public void SetCurrentLineBlame(int line, string? ghostText)
    {
        _blameLine = line;
        _blameGhostText = ghostText;
        InvalidateVisual();
    }

    public void RefreshFoldingRegions()
    {
        _foldRegionsByLine.Clear();
        if (_document is null)
        {
            return;
        }

        foreach (var region in CodeFoldingService.ComputeRegions(_document.GetText()))
        {
            _foldRegionsByLine.TryAdd(region.StartLine, region);
        }
    }

    private bool IsLineHiddenByFold(int lineIndex)
    {
        if (_foldedStartLines.Count == 0)
        {
            return false;
        }

        foreach (var startLine in _foldedStartLines)
        {
            if (_foldRegionsByLine.TryGetValue(startLine, out var region) &&
                lineIndex > region.StartLine && lineIndex <= region.EndLine)
            {
                return true;
            }
        }

        return false;
    }

    public void SetGitLineChanges(IReadOnlyList<LineChangeMarker>? markers)
    {
        _gitLineChanges.Clear();
        if (markers is not null)
        {
            foreach (var m in markers)
            {
                _gitLineChanges[m.Line - 1] = m.Kind;
            }
        }

        InvalidateVisual();
    }
    private static readonly Cursor IbeamCursor = new(StandardCursorType.Ibeam);

    private IBrush? _backgroundBrush;
    private IBrush? _foregroundBrush;
    private IBrush? _lineHighlightBrush;
    private IBrush? _selectionBrush;
    private IBrush? _gutterForegroundBrush;
    private IBrush? _borderBrush;
    private IBrush? _cursorBrush;
    private IBrush? _popoverBrush;
    private IBrush? _popoverForegroundBrush;
    private IBrush? _accentBrush;
    private IBrush? _errorBrush;
    private IBrush? _warningBrush;
    private IBrush? _infoBrush;
    private IBrush? _breakpointBrush;
    private IBrush? _breakpointDisabledBrush;
    private IBrush? _breakpointUnverifiedBrush;
    private IBrush? _breakpointConditionalBrush;
    private IBrush? _executionLineBrush;
    private IBrush? _executionArrowBrush;
    private readonly Dictionary<string, IBrush> _tokenBrushCache = new(StringComparer.OrdinalIgnoreCase);

    public void AttachDebugService(DebugService? debugService)
    {
        if (_debugService is not null)
        {
            _debugService.Breakpoints.FileBreakpointsChanged -= OnDebugVisualChanged;
            _debugService.Breakpoints.StatusesChanged -= OnDebugVisualChanged;
            _debugService.ActiveFrameChanged -= OnDebugFrameChanged;
            _debugService.StateChanged -= OnDebugStateChangedForDataTip;
        }

        _debugService = debugService;
        if (_debugService is not null)
        {
            _debugService.Breakpoints.FileBreakpointsChanged += OnDebugVisualChanged;
            _debugService.Breakpoints.StatusesChanged += OnDebugVisualChanged;
            _debugService.ActiveFrameChanged += OnDebugFrameChanged;
            _debugService.StateChanged += OnDebugStateChangedForDataTip;
            EnsureDataTipPopup();
        }
        else
        {
            HideDataTip();
        }

        InvalidateVisual();
    }

    private void OnDebugStateChangedForDataTip(object? sender, DebugSessionState state)
    {
        if (state != DebugSessionState.Paused)
        {
            Dispatcher.UIThread.Post(HideDataTip);
        }
    }

    public (double LeftX, double TopY, double LineHeight) GetLineAnchor(int line)
    {
        var leftX = GetGutterWidth() + 16;
        if (_document is null || _document.LineCount == 0)
        {
            return (leftX, 0, _lineHeight);
        }

        var lineIndex = Math.Clamp(line - 1, 0, _document.LineCount - 1);
        var topY = GetLineTopY(lineIndex) - _verticalOffset;
        return (leftX, topY, _lineHeight);
    }

    private void EnsureDataTipPopup()
    {
        _dataTipPopup ??= new DebugDataTipPopup(this);
        if (_dataTipTimer is null)
        {
            _dataTipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _dataTipTimer.Tick += async (_, _) => await EvaluateAndShowDataTipAsync();
        }
    }

    private void ScheduleDataTip(Point point)
    {
        if (_debugService is null || _debugService.State != DebugSessionState.Paused || _document is null)
        {
            HideDataTip();
            return;
        }

        if (point.X <= GetGutterWidth())
        {
            _dataTipTimer?.Stop();
            _dataTipPopup?.ScheduleHide();
            return;
        }

        if (_dataTipPopup?.IsOpen == true && _dataTipPopup.IsPointerOver)
        {
            _dataTipTimer?.Stop();
            return;
        }

        var offset = HitTestOffset(point);
        var expr = ExtractDebugExpressionAt(offset);
        if (string.IsNullOrWhiteSpace(expr))
        {
            _dataTipTimer?.Stop();
            _pendingDataTipExpr = null;
            _dataTipPopup?.ScheduleHide();
            return;
        }

        if (string.Equals(expr, _dataTipPopup?.CurrentExpression, StringComparison.Ordinal) && _dataTipPopup?.IsOpen == true)
        {
            return;
        }

        _pendingDataTipExpr = expr;
        _pendingDataTipPoint = point;
        _dataTipTimer?.Stop();
        _dataTipTimer?.Start();
    }

    private async Task EvaluateAndShowDataTipAsync()
    {
        _dataTipTimer?.Stop();
        var expr = _pendingDataTipExpr;
        var point = _pendingDataTipPoint;
        if (_debugService is null || _debugService.State != DebugSessionState.Paused || string.IsNullOrWhiteSpace(expr))
        {
            return;
        }

        _dataTipCts?.Cancel();
        _dataTipCts?.Dispose();
        var cts = new CancellationTokenSource();
        _dataTipCts = cts;

        try
        {
            var result = await _debugService.EvaluateAsync(expr, DebugEvaluateContext.Hover, cts.Token);
            if (!result.IsError && result.VariablesReference == 0 && result.Result.StartsWith('{'))
            {
                var watchResult = await _debugService.EvaluateAsync(expr, DebugEvaluateContext.Watch, cts.Token);
                if (!watchResult.IsError && watchResult.VariablesReference > 0)
                {
                    result = watchResult;
                }
                else if (_debugService.ActiveFrameId is int frameId)
                {
                    var scopes = await _debugService.GetScopesAsync(frameId, cts.Token);
                    foreach (var scope in scopes.Where(s => !s.Expensive))
                    {
                        var vars = await _debugService.GetVariablesAsync(scope.VariablesReference, cts.Token);
                        var match = vars.FirstOrDefault(v => string.Equals(v.Name, expr, StringComparison.Ordinal));
                        if (match is not null && match.VariablesReference > 0)
                        {
                            result = new DebugEvaluateResult(match.Value, match.Type, match.VariablesReference);
                            break;
                        }
                    }
                }
            }

            if (cts.IsCancellationRequested || result.IsError)
            {
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (!cts.IsCancellationRequested && _debugService?.State == DebugSessionState.Paused)
                {
                    EnsureDataTipPopup();
                    _dataTipPopup!.Show(_debugService, expr, result, point);
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void HideDataTip()
    {
        _dataTipTimer?.Stop();
        _pendingDataTipExpr = null;
        _dataTipCts?.Cancel();
        _dataTipPopup?.Hide();
    }

    private string? ExtractDebugExpressionAt(int offset)
    {
        if (_document is null || _document.Length == 0)
        {
            return null;
        }

        var idx = Math.Clamp(offset, 0, _document.Length - 1);
        var (lineIndex, col) = _document.GetPosition(idx);
        var line = _document.GetLine(lineIndex);
        if (col >= line.Length)
        {
            return null;
        }

        static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_';
        if (!IsIdentChar(line[col]))
        {
            return null;
        }

        // Expand left across identifiers and dots (e.g. user.Address.City)
        var start = col;
        while (start > 0 && (IsIdentChar(line[start - 1]) || line[start - 1] == '.'))
        {
            start--;
        }

        // Expand right to end of the hovered identifier segment
        var end = col;
        while (end < line.Length && IsIdentChar(line[end]))
        {
            end++;
        }

        var expr = line[start..end].Trim('.');
        if (string.IsNullOrWhiteSpace(expr) || expr.Length > 120)
        {
            return null;
        }

        // Skip obvious C# keywords that cannot be evaluated as variables
        return expr is "if" or "else" or "for" or "foreach" or "while" or "do" or "switch" or "case"
            or "return" or "break" or "continue" or "new" or "var" or "class" or "struct" or "record"
            or "public" or "private" or "protected" or "internal" or "static" or "readonly" or "const"
            or "async" or "await" or "void" or "int" or "string" or "bool" or "double" or "float"
            or "decimal" or "long" or "byte" or "char" or "object" or "using" or "namespace" or "try"
            or "catch" or "finally" or "throw" or "true" or "false" or "null"
            ? null
            : expr;
    }

    public void SelectRange(int startOffset, int length)
    {
        if (_document is null)
        {
            return;
        }

        var start = Math.Clamp(startOffset, 0, _document.Length);
        var end = Math.Clamp(startOffset + Math.Max(0, length), start, _document.Length);
        _selectionAnchor = end > start ? start : -1;
        _caretOffset = end;

        var lineIdx = _document.GetLineFromOffset(start);
        var targetY = GetLineTopY(lineIdx);
        if (targetY < _verticalOffset || targetY + _lineHeight > _verticalOffset + Bounds.Height)
        {
            _verticalOffset = Math.Max(0, targetY - Bounds.Height * 0.35);
            ClampScrollOffsets();
        }

        ResetCaretBlink();
        EmitCaretPosition();
        ViewportChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    public void GoToLine(int line, int column = 1)
    {
        if (_document is null || _document.LineCount == 0)
        {
            return;
        }

        var lineIdx = Math.Clamp(line - 1, 0, _document.LineCount - 1);
        var lineStart = _document.GetLineStartOffset(lineIdx);
        var lineLen = _document.GetLine(lineIdx).Length;
        var colOffset = Math.Clamp(column - 1, 0, lineLen);
        _caretOffset = lineStart + colOffset;
        _selectionAnchor = -1;

        var targetY = GetLineTopY(lineIdx);
        if (targetY < _verticalOffset || targetY + _lineHeight > _verticalOffset + Bounds.Height)
        {
            _verticalOffset = Math.Max(0, targetY - Bounds.Height * 0.35);
            ClampScrollOffsets();
        }

        ResetCaretBlink();
        EmitCaretPosition();
        ViewportChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    private void OnDebugVisualChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(InvalidateVisual);

    private void OnDebugVisualChanged(object? sender, string filePath) =>
        Dispatcher.UIThread.Post(InvalidateVisual);

    private void OnDebugFrameChanged(object? sender, DebugStackFrame? frame) =>
        Dispatcher.UIThread.Post(InvalidateVisual);

    public TextDocument? Document => _document;
    public int CaretOffset => _caretOffset;
    public string GetSelectedText()
    {
        if (_document is null || !TryGetSelectionRange(out var start, out var end))
        {
            return string.Empty;
        }

        return _document.GetText(start, end - start);
    }
    public double VerticalOffset => _verticalOffset;
    public double HorizontalOffset => _horizontalOffset;

    public int FirstVisibleLine => _document is null ? 0 : GetLineIndexFromDocumentY(_verticalOffset);
    public int VisibleLineCount => _lineHeight > 0 ? Math.Max(1, (int)Math.Ceiling(Bounds.Height / _lineHeight)) : 1;

    public event EventHandler? ViewportChanged;
    public event EventHandler<(int Line, int Column)>? CaretPositionChanged;
    public event EventHandler<TextDocument>? SaveRequested;
    public event EventHandler<IReadOnlyDictionary<int, DiagnosticSeverity>>? LineMarkersChanged;
    public event EventHandler<TextDocument>? DocumentModified;
    public event EventHandler<(TextDocument Document, int Position, bool IsExplicit)>? CompletionRequested;
    public event EventHandler<(TextDocument Document, int Position)>? DefinitionRequested;
    public event EventHandler<(TextDocument Document, int Position)>? ImplementationsRequested;
    public event EventHandler<(TextDocument Document, int Position)>? ReferencesRequested;
    public event EventHandler? NavigateBackRequested;
    public event EventHandler<(TextDocument Document, int Position)>? SignatureHelpRequested;
    public event EventHandler<(TextDocument Document, int Position)>? CodeActionsRequested;
    public event EventHandler<CodeActionItem>? MultiFileCodeActionRequested;

    public CodeEditorControl()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Ibeam);

        _caretBlinkTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(530)
        };
        _caretBlinkTimer.Tick += (_, _) =>
        {
            if (IsFocused)
            {
                _caretVisible = !_caretVisible;
                InvalidateVisual();
            }
        };

        UpdateFontMetrics();
    }

    public void Initialize(IThemeService themeService, UiSettingsService uiSettings)
    {
        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnThemeChanged;
        }

        if (_uiSettings is not null)
        {
            _uiSettings.EditorFontChanged -= OnEditorFontChanged;
            _uiSettings.ShowWhitespaceChanged -= OnShowWhitespaceChanged;
            _uiSettings.InsertSpacesChanged -= OnInsertSpacesChanged;
            _uiSettings.WordWrapChanged -= OnWordWrapChanged;
        }

        _themeService = themeService;
        _uiSettings = uiSettings;
        _themeService.ThemeChanged += OnThemeChanged;
        _uiSettings.EditorFontChanged += OnEditorFontChanged;
        _uiSettings.ShowWhitespaceChanged += OnShowWhitespaceChanged;
        _uiSettings.InsertSpacesChanged += OnInsertSpacesChanged;
        _uiSettings.WordWrapChanged += OnWordWrapChanged;

        _showWhitespace = uiSettings.ShowWhitespace;
        _insertSpaces = uiSettings.InsertSpaces;
        _wordWrap = uiSettings.WordWrap;
        ApplyFont(uiSettings.EditorFontFamily, uiSettings.EditorFontSize);
        InvalidateThemeCache();
    }

    public void SetDocument(TextDocument? document)
    {
        if (_document is not null)
        {
            _document.ContentChanged -= OnDocumentContentChanged;
        }

        _document = document;
        if (_document is not null)
        {
            _document.ContentChanged += OnDocumentContentChanged;
        }

        _caretOffset = 0;
        _selectionAnchor = -1;
        _verticalOffset = 0;
        _horizontalOffset = 0;
        _highlightSpans = [];
        _inlayHints = [];
        _diagnostics = [];
        _completionItems = [];
        _signatureHelp = null;
        _codeActions = [];
        _hoverTipText = null;

        EmitLineMarkers();
        EmitCaretPosition();
        EmitViewportChanged();
        InvalidateVisual();
    }

    public void ApplyFont(string fontFamilyName, double fontSize)
    {
        const string monoFallbacks = "JetBrainsMono Nerd Font, JetBrainsMono NF, JetBrains Mono, Adwaita Mono, Cascadia Code, Consolas, Liberation Mono, Noto Sans Mono, monospace";
        var fallbackChain = string.IsNullOrWhiteSpace(fontFamilyName)
            ? monoFallbacks
            : $"{fontFamilyName}, {monoFallbacks}";

        _typeface = new Typeface(new FontFamily(fallbackChain));
        _fontSize = UiSettingsService.ClampFontSize(fontSize);
        UpdateFontMetrics();
        ClampScrollOffsets();
        EmitViewportChanged();
        InvalidateVisual();
    }

    public void ScrollToFraction(double fraction)
    {
        if (_document is null)
        {
            return;
        }

        var maxOffset = GetMaxVerticalOffset();
        _verticalOffset = Math.Clamp(fraction * maxOffset, 0, maxOffset);
        EmitViewportChanged();
        InvalidateVisual();
    }

    /// <summary>
    /// Plugin API: nastaví sémantické/syntaktické zvýraznění pro aktuální verzi dokumentu.
    /// </summary>
    public void SetHighlightSpans(int documentVersion, IReadOnlyList<HighlightSpan>? spans)
    {
        if (_document is null || _document.Version != documentVersion)
        {
            return;
        }

        _highlightSpans = spans ?? [];
        InvalidateVisual();
    }

    /// <summary>
    /// Plugin API: nastaví inline nápovědy typů (např. odvozený typ za <c>var</c>) pro aktuální verzi dokumentu.
    /// </summary>
    public void SetInlayHints(int documentVersion, IReadOnlyList<InlayHint>? hints)
    {
        if (_document is null || _document.Version != documentVersion)
        {
            return;
        }

        _inlayHints = hints ?? [];
        InvalidateVisual();
    }

    public event EventHandler<(IDocument Document, IReadOnlyList<DiagnosticItem> Diagnostics)>? DiagnosticsChanged;

    /// <summary>
    /// Plugin API: nastaví diagnostiky (info/warning/error) pro podtržení v textu i zvýraznění na minimapě.
    /// </summary>
    public void SetDiagnostics(int documentVersion, IReadOnlyList<DiagnosticItem>? diagnostics)
    {
        if (_document is null || _document.Version != documentVersion)
        {
            return;
        }

        _diagnostics = diagnostics ?? [];
        EmitLineMarkers();
        DiagnosticsChanged?.Invoke(this, (_document, _diagnostics));
        InvalidateVisual();
    }

    public void SetCodeLensItems(IReadOnlyList<CodeLensItem>? items)
    {
        _codeLensItems.Clear();
        _codeLensLines.Clear();
        _codeLensHitTargets.Clear();
        _hoveredCodeLensIndex = -1;
        if (items is not null && items.Count > 0)
        {
            _codeLensItems.AddRange(items);
            foreach (var item in items)
            {
                var lineIdx = item.Line - 1;
                if (lineIdx >= 0)
                {
                    _codeLensLines.Add(lineIdx);
                }
            }
        }

        InvalidateVisual();
    }

    /// <summary>
    /// Plugin API: zobrazí položky auto-completion popupu u aktuálního kurzoru.
    /// </summary>
    public void SetCompletionItems(IReadOnlyList<CompletionItem>? items)
    {
        _completionItems = items ?? [];
        _selectedCompletionIndex = 0;
        _completionScrollOffset = 0;
        InvalidateVisual();
    }

    public void HideCompletion()
    {
        if (_completionItems.Count == 0)
        {
            return;
        }

        _completionItems = [];
        _selectedCompletionIndex = 0;
        _completionScrollOffset = 0;
        InvalidateVisual();
    }

    public void SetSignatureHelp(SignatureHelpResult? help)
    {
        _signatureHelp = help;
        _activeSignatureOverloadIndex = help is { Overloads.Count: > 0 }
            ? Math.Clamp(help.ActiveOverloadIndex, 0, help.Overloads.Count - 1)
            : 0;
        InvalidateVisual();
    }

    public void HideSignatureHelp()
    {
        if (_signatureHelp is null)
        {
            return;
        }

        _signatureHelp = null;
        _activeSignatureOverloadIndex = 0;
        InvalidateVisual();
    }

    public void SetCodeActions(IReadOnlyList<CodeActionItem>? actions)
    {
        _codeActions = actions ?? [];
        _selectedCodeActionIndex = 0;
        InvalidateVisual();
    }

    public void HideCodeActions()
    {
        if (_codeActions.Count == 0)
        {
            return;
        }

        _codeActions = [];
        _selectedCodeActionIndex = 0;
        InvalidateVisual();
    }

    public (int Start, int End) GetSelectionBoundsOrCaret()
    {
        if (TryGetSelectionRange(out var start, out var end))
        {
            return (start, end);
        }

        return (_caretOffset, _caretOffset);
    }

    public void TriggerCodeActions()
    {
        if (_document is null)
        {
            return;
        }

        HideCompletion();
        CodeActionsRequested?.Invoke(this, (_document, _caretOffset));
    }

    public void ApplySelectedCodeAction()
    {
        if (_document is null || _codeActions.Count == 0)
        {
            return;
        }

        var index = Math.Clamp(_selectedCodeActionIndex, 0, _codeActions.Count - 1);
        var action = _codeActions[index];
        HideCodeActions();

        if (action.AdditionalFileEdits is { Count: > 0 } || !string.IsNullOrWhiteSpace(action.NewFilePath))
        {
            MultiFileCodeActionRequested?.Invoke(this, action);
            return;
        }

        ApplyEditsToCurrentDocument(action.Edits);
    }

    public void ApplyEditsToCurrentDocument(IReadOnlyList<TextEdit> edits)
    {
        if (_document is null || edits.Count == 0)
        {
            return;
        }

        // Aplikujeme edity od konce dokumentu, aby se neposunuly offsety.
        var caretDelta = 0;
        foreach (var edit in edits.OrderByDescending(e => e.Start))
        {
            var clampedStart = Math.Clamp(edit.Start, 0, _document.Length);
            var clampedLen = Math.Clamp(edit.Length, 0, _document.Length - clampedStart);
            _document.Replace(clampedStart, clampedLen, edit.NewText);
            if (clampedStart <= _caretOffset)
            {
                caretDelta += edit.NewText.Length - clampedLen;
            }
        }

        _caretOffset = Math.Clamp(_caretOffset + caretDelta, 0, _document.Length);
        _selectionAnchor = -1;
        ResetCaretBlink();
        EnsureCaretVisible();
        EmitCaretPosition();
        DocumentModified?.Invoke(this, _document);
        InvalidateVisual();
    }

    public void CommitSelectedCompletion()
    {
        if (_document is null || _completionItems.Count == 0)
        {
            return;
        }

        var index = Math.Clamp(_selectedCompletionIndex, 0, _completionItems.Count - 1);
        var item = _completionItems[index];
        var insertText = string.IsNullOrEmpty(item.InsertText) ? item.Label : item.InsertText;

        var prefixStart = FindIdentifierPrefixStart(_document, _caretOffset);
        var replaceLen = Math.Max(0, _caretOffset - prefixStart);

        // V markup jazycích (AXAML / XAML / XML / HTML / Razor) po vložení atributu `Attr=""`
        // přesuneme kurzor doprostřed uvozovek a rovnou nabídneme doplnění hodnoty.
        // Pokud už za kurzorem následuje `=`, uvozovky nepřidáváme.
        var placeCaretInsideQuotes = false;
        if (IsMarkupLanguage(_document) && insertText.EndsWith("=\"\"", StringComparison.Ordinal))
        {
            if (_caretOffset < _document.Length && _document.GetText(_caretOffset, 1) == "=")
            {
                insertText = insertText[..^3];
            }
            else
            {
                placeCaretInsideQuotes = true;
            }
        }

        HideCompletion();

        if (replaceLen > 0)
        {
            _document.Replace(prefixStart, replaceLen, insertText);
        }
        else
        {
            _document.Insert(_caretOffset, insertText);
        }

        _caretOffset = prefixStart + insertText.Length - (placeCaretInsideQuotes ? 1 : 0);

        // Automatické doplnění `using <Namespace>;` (nebo `@using <Namespace>` v Razor souborech),
        // pokud položka pochází z dosud neimportovaného namespace.
        if (!string.IsNullOrWhiteSpace(item.RequiredNamespace))
        {
            var addedLen = TryInsertUsingDirective(_document, item.RequiredNamespace);
            _caretOffset += addedLen;
        }

        _selectionAnchor = -1;
        ResetCaretBlink();
        EnsureCaretVisible();
        EmitCaretPosition();
        DocumentModified?.Invoke(this, _document);
        InvalidateVisual();

        if (placeCaretInsideQuotes)
        {
            CompletionRequested?.Invoke(this, (_document, _caretOffset, true));
        }
    }

    private static bool IsRazorDocument(TextDocument document)
    {
        if (string.Equals(document.LanguageId, "razor", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var path = document.FilePath;
        return !string.IsNullOrEmpty(path) &&
               (path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsMarkupDocument(TextDocument document)
    {
        if (document.LanguageId is "xaml" or "xml")
        {
            return true;
        }

        var path = document.FilePath;
        return !string.IsNullOrEmpty(path) &&
               (path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsRazorHeaderDirective(string trimmedLine)
    {
        return trimmedLine.StartsWith("@page", StringComparison.Ordinal) ||
               trimmedLine.StartsWith("@namespace ", StringComparison.Ordinal) ||
               trimmedLine.StartsWith("@layout ", StringComparison.Ordinal) ||
               trimmedLine.StartsWith("@inherits ", StringComparison.Ordinal) ||
               trimmedLine.StartsWith("@implements ", StringComparison.Ordinal) ||
               trimmedLine.StartsWith("@attribute ", StringComparison.Ordinal) ||
               trimmedLine.StartsWith("@typeparam ", StringComparison.Ordinal) ||
               trimmedLine.StartsWith("@rendermode ", StringComparison.Ordinal) ||
               trimmedLine.StartsWith("@model ", StringComparison.Ordinal);
    }

    private static bool IsInsideRazorCodeBlock(string text, int position)
    {
        var i = 0;
        var len = text.Length;
        while (i < len && i <= position)
        {
            if (text[i] == '@' && i + 1 < len && text[i + 1] == '*')
            {
                var close = text.IndexOf("*@", i + 2, StringComparison.Ordinal);
                i = close >= 0 ? close + 2 : len;
                continue;
            }

            if (text[i] != '@')
            {
                i++;
                continue;
            }

            var next = i + 1;
            if (next >= len)
            {
                break;
            }

            var bracePos = -1;
            if (text[next] == '{')
            {
                bracePos = next;
            }
            else if (MatchesRazorWord(text, next, "code", out var afterCode))
            {
                var p = afterCode;
                while (p < len && char.IsWhiteSpace(text[p])) p++;
                if (p < len && text[p] == '{') bracePos = p;
            }
            else if (MatchesRazorWord(text, next, "functions", out var afterFn))
            {
                var p = afterFn;
                while (p < len && char.IsWhiteSpace(text[p])) p++;
                if (p < len && text[p] == '{') bracePos = p;
            }

            if (bracePos >= 0)
            {
                var depth = 0;
                var end = len;
                for (var j = bracePos; j < len; j++)
                {
                    var c = text[j];
                    if (c is '"' or '\'')
                    {
                        var q = c;
                        j++;
                        while (j < len)
                        {
                            if (text[j] == '\\' && j + 1 < len) { j += 2; continue; }
                            if (text[j] == q) break;
                            j++;
                        }

                        continue;
                    }

                    if (c == '/' && j + 1 < len && text[j + 1] == '/')
                    {
                        var nl = text.IndexOf('\n', j + 2);
                        j = nl >= 0 ? nl : len;
                        continue;
                    }

                    if (c == '/' && j + 1 < len && text[j + 1] == '*')
                    {
                        var closeComment = text.IndexOf("*/", j + 2, StringComparison.Ordinal);
                        j = closeComment >= 0 ? closeComment + 1 : len;
                        continue;
                    }

                    if (c == '{') depth++;
                    else if (c == '}')
                    {
                        depth--;
                        if (depth == 0)
                        {
                            end = j;
                            break;
                        }
                    }
                }

                if (position > bracePos && position <= end)
                {
                    return true;
                }

                i = end + 1;
                continue;
            }

            i++;
        }

        return false;
    }

    private static bool MatchesRazorWord(string text, int start, string word, out int end)
    {
        end = start;
        if (start + word.Length > text.Length ||
            string.CompareOrdinal(text, start, word, 0, word.Length) != 0)
        {
            return false;
        }

        var after = start + word.Length;
        if (after < text.Length && (char.IsLetterOrDigit(text[after]) || text[after] == '_'))
        {
            return false;
        }

        end = after;
        return true;
    }

    private static int TryInsertUsingDirective(TextDocument document, string ns)
    {
        var isRazor = IsRazorDocument(document);
        var directive = isRazor ? $"@using {ns}" : $"using {ns};";
        var normalizedNs = ns.Trim();

        // Check for an existing exact using / @using directive before inserting.
        for (var i = 0; i < document.LineCount; i++)
        {
            var trimmed = document.GetLine(i).Trim();
            if (isRazor)
            {
                if (trimmed.StartsWith("@using ", StringComparison.Ordinal))
                {
                    var existingNs = trimmed["@using ".Length..].Trim().TrimEnd(';').Trim();
                    if (string.Equals(existingNs, normalizedNs, StringComparison.Ordinal))
                    {
                        return 0;
                    }
                }
            }
            else if (string.Equals(trimmed, directive, StringComparison.Ordinal))
            {
                return 0;
            }
        }

        var lastUsingEnd = -1;
        var lastHeaderEnd = -1;
        var lineIndex = 0;
        while (lineIndex < document.LineCount)
        {
            var line = document.GetLine(lineIndex).TrimStart();
            if (isRazor)
            {
                if (line.StartsWith("@using ", StringComparison.Ordinal))
                {
                    lastUsingEnd = document.GetLineStartOffset(lineIndex) + document.GetLineLength(lineIndex);
                    lineIndex++;
                    continue;
                }

                if (IsRazorHeaderDirective(line))
                {
                    lastHeaderEnd = document.GetLineStartOffset(lineIndex) + document.GetLineLength(lineIndex);
                    lineIndex++;
                    continue;
                }

                if (line.Length == 0 || line.StartsWith("@*", StringComparison.Ordinal))
                {
                    lineIndex++;
                    continue;
                }

                break;
            }

            if (line.StartsWith("using ", StringComparison.Ordinal) && line.EndsWith(';'))
            {
                lastUsingEnd = document.GetLineStartOffset(lineIndex) + document.GetLineLength(lineIndex);
                lineIndex++;
                continue;
            }

            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
            {
                lineIndex++;
                continue;
            }

            break;
        }

        var anchorEnd = lastUsingEnd >= 0 ? lastUsingEnd : lastHeaderEnd;
        int insertOffset;
        string insertText;
        if (anchorEnd >= 0)
        {
            insertOffset = anchorEnd;
            insertText = $"{document.LineEnding}{directive}";
        }
        else
        {
            insertOffset = 0;
            insertText = $"{directive}{document.LineEnding}";
        }

        document.Insert(insertOffset, insertText);
        return insertText.Length;
    }

    private static int FindIdentifierPrefixStart(TextDocument document, int offset)
    {
        var line = document.GetLineFromOffset(offset);
        var lineStart = document.GetLineStartOffset(line);
        var lineText = document.GetLine(line);
        var col = Math.Clamp(offset - lineStart, 0, lineText.Length);
        var startCol = col;
        while (startCol > 0 && (char.IsLetterOrDigit(lineText[startCol - 1]) || lineText[startCol - 1] == '_'))
        {
            startCol--;
        }

        return lineStart + startCol;
    }

    /// <summary>
    /// Plugin API: zobrazí nebo skryje tooltip / tip nad kódem.
    /// </summary>
    public void ShowHoverTip(string? text, Point position)
    {
        _hoverTipText = string.IsNullOrWhiteSpace(text) ? null : text;
        _hoverTipPosition = position;
        InvalidateVisual();
    }

    public void HideHoverTip()
    {
        if (_hoverTipText is null)
        {
            return;
        }

        _hoverTipText = null;
        InvalidateVisual();
    }

    public void InvalidateThemeCache()
    {
        _backgroundBrush = null;
        _foregroundBrush = null;
        _lineHighlightBrush = null;
        _selectionBrush = null;
        _gutterForegroundBrush = null;
        _borderBrush = null;
        _cursorBrush = null;
        _popoverBrush = null;
        _popoverForegroundBrush = null;
        _accentBrush = null;
        _errorBrush = null;
        _warningBrush = null;
        _infoBrush = null;
        _breakpointBrush = null;
        _breakpointDisabledBrush = null;
        _breakpointUnverifiedBrush = null;
        _breakpointConditionalBrush = null;
        _executionLineBrush = null;
        _executionArrowBrush = null;
        _tokenBrushCache.Clear();
        InvalidateVisual();
    }

    private void UpdateFontMetrics()
    {
        var sample = new FormattedText(
            "M",
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            _typeface,
            _fontSize,
            Brushes.White);

        _charWidth = Math.Max(4.0, sample.WidthIncludingTrailingWhitespace);
        _lineHeight = Math.Max(_fontSize * 1.45, Math.Ceiling(sample.Height + 2));
    }

    private void EnsureBrushes()
    {
        if (_backgroundBrush is not null)
        {
            return;
        }

        _backgroundBrush = ResolveBrush("Editor.Background") ?? Brushes.Transparent;
        _foregroundBrush = ResolveBrush("Editor.Foreground") ?? Brushes.Gray;
        _lineHighlightBrush = ResolveBrush("Editor.LineHighlight") ?? Brushes.Transparent;
        _selectionBrush = ResolveBrush("Editor.Selection") ?? Brushes.Transparent;
        _gutterForegroundBrush = ResolveBrush("Editor.GutterForeground") ?? _foregroundBrush;
        _borderBrush = ResolveBrush("Theme.Border") ?? Brushes.Transparent;
        _cursorBrush = ResolveBrush("Editor.Cursor") ?? _foregroundBrush;
        _popoverBrush = ResolveBrush("Theme.Popover") ?? _backgroundBrush;
        _popoverForegroundBrush = ResolveBrush("Theme.PopoverForeground") ?? _foregroundBrush;
        _accentBrush = ResolveBrush("Theme.Accent") ?? _selectionBrush;
        _errorBrush = ResolveBrush("Token.Diagnostic.Error") ?? _foregroundBrush;
        _warningBrush = ResolveBrush("Token.Diagnostic.Warning") ?? _foregroundBrush;
        _infoBrush = ResolveBrush("Token.Diagnostic.Info") ?? _foregroundBrush;
        _breakpointBrush = ResolveBrush("Editor.Breakpoint") ?? _errorBrush;
        _breakpointDisabledBrush = ResolveBrush("Editor.BreakpointDisabled") ?? _gutterForegroundBrush;
        _breakpointUnverifiedBrush = ResolveBrush("Editor.BreakpointUnverified") ?? _gutterForegroundBrush;
        _breakpointConditionalBrush = ResolveBrush("Editor.BreakpointConditional") ?? _warningBrush;
        _executionLineBrush = ResolveBrush("Editor.ExecutionLine") ?? _lineHighlightBrush;
        _executionArrowBrush = ResolveBrush("Editor.ExecutionArrow") ?? _warningBrush;
    }

    private IBrush? ResolveBrush(string key) =>
        Application.Current?.TryFindResource(key, out var value) == true && value is IBrush brush
            ? brush
            : null;

    private IBrush ResolveTokenBrush(string classification)
    {
        if (_tokenBrushCache.TryGetValue(classification, out var cached))
        {
            return cached;
        }

        var normalized = string.Join('.', classification.Split('.').Select(p =>
            p.Length > 0 ? char.ToUpperInvariant(p[0]) + p[1..] : p));
        var brush = ResolveBrush($"Token.{normalized}") ?? _foregroundBrush!;
        _tokenBrushCache[classification] = brush;
        return brush;
    }

    private double GetGutterWidth()
    {
        var lineCount = Math.Max(1, _document?.LineCount ?? 1);
        var digits = Math.Max(3, (int)Math.Floor(Math.Log10(lineCount)) + 1);
        return BreakpointColumnWidth + GutterPaddingLeft + digits * _charWidth + GutterPaddingRight;
    }

    private double GetTextOriginX() => GetGutterWidth() + TextPaddingLeft;

    private double GetMaxVerticalOffset()
    {
        if (_document is null)
        {
            return 0;
        }

        var totalHeight = _document.LineCount * _lineHeight + _codeLensLines.Count * CodeLensHeight;
        return Math.Max(0, totalHeight - Math.Max(0, Bounds.Height - _lineHeight));
    }

    private double GetMaxHorizontalOffset()
    {
        if (_document is null || _wordWrap || _charWidth <= 0)
        {
            return 0;
        }

        var textAreaWidth = Math.Max(0, Bounds.Width - GetTextOriginX() - 16);
        if (textAreaWidth <= 0)
        {
            return 0;
        }

        var maxLineCols = 0;
        var lineCount = _document.LineCount;
        var firstCheck = Math.Clamp(FirstVisibleLine - 20, 0, Math.Max(0, lineCount - 1));
        var lastCheck = Math.Min(lineCount - 1, firstCheck + VisibleLineCount + 40);
        for (var i = firstCheck; i <= lastCheck; i++)
        {
            var lineText = _document.GetLine(i);
            var cols = 0;
            foreach (var ch in lineText)
            {
                cols += ch == '\t' ? SpacesPerTab : 1;
            }

            if (cols > maxLineCols)
            {
                maxLineCols = cols;
            }
        }

        var contentWidth = maxLineCols * _charWidth + 32;
        return Math.Max(0, contentWidth - textAreaWidth);
    }

    private void ClampScrollOffsets()
    {
        _verticalOffset = Math.Clamp(_verticalOffset, 0, GetMaxVerticalOffset());
        _horizontalOffset = _wordWrap
            ? 0
            : Math.Clamp(_horizontalOffset, 0, GetMaxHorizontalOffset());
    }

    private void DrawCodeLensItems(
        DrawingContext context,
        double textOriginX,
        double gutterWidth,
        double width,
        double height)
    {
        _codeLensHitTargets.Clear();
        if (_document is null || _codeLensItems.Count == 0)
        {
            return;
        }

        var lensFontSize = Math.Max(9.5, _fontSize * 0.78);
        var defaultBrush = _gutterForegroundBrush ?? _foregroundBrush;
        var hoverBrush = ResolveBrush("Token.Syntax.Type") ?? _foregroundBrush;
        var itemIndex = 0;

        foreach (var lineGroup in _codeLensItems.GroupBy(i => i.Line))
        {
            var lineIdx = lineGroup.Key - 1;
            if (lineIdx < 0 || lineIdx >= _document.LineCount)
            {
                itemIndex += lineGroup.Count();
                continue;
            }

            var declY = GetLineTopY(lineIdx) - _verticalOffset;
            if (declY + _lineHeight < -CodeLensHeight || declY - CodeLensHeight > height)
            {
                itemIndex += lineGroup.Count();
                continue;
            }

            var lineText = _document.GetLine(lineIdx);
            var indentLen = 0;
            while (indentLen < lineText.Length && (lineText[indentLen] == ' ' || lineText[indentLen] == '\t'))
            {
                indentLen++;
            }

            var lineStartOffset = _document.GetLineStartOffset(lineIdx);
            var currentX = textOriginX + MeasureColumnX(lineText, lineStartOffset, indentLen) - _horizontalOffset;
            if (currentX < gutterWidth)
            {
                currentX = gutterWidth + 6;
            }

            var isFirstInLine = true;
            foreach (var item in lineGroup)
            {
                var thisIndex = itemIndex++;
                if (!isFirstInLine)
                {
                    var sepText = new FormattedText(
                        "  ·  ",
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        _typeface,
                        lensFontSize,
                        defaultBrush);
                    var sepY = declY - CodeLensHeight + Math.Max(0, (CodeLensHeight - sepText.Height) * 0.5);
                    if (sepY + sepText.Height >= 0 && sepY <= height && currentX <= width)
                    {
                        context.DrawText(sepText, new Point(currentX, sepY));
                    }

                    currentX += sepText.Width;
                }

                isFirstInLine = false;
                var isHovered = thisIndex == _hoveredCodeLensIndex;
                var ft = new FormattedText(
                    item.Label,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    _typeface,
                    lensFontSize,
                    isHovered ? hoverBrush : defaultBrush);

                var y = declY - CodeLensHeight + Math.Max(0, (CodeLensHeight - ft.Height) * 0.5);
                if (y + ft.Height >= 0 && y <= height && currentX <= width)
                {
                    var rect = new Rect(currentX, y, ft.Width, ft.Height);
                    context.DrawText(ft, new Point(rect.X, rect.Y));
                    _codeLensHitTargets.Add((rect, item, thisIndex));
                }

                currentX += ft.Width;
            }
        }
    }

    private void DrawHorizontalScrollbar(DrawingContext context, double width, double height, double textOriginX)
    {
        _hScrollTrackRect = default;
        _hScrollThumbRect = default;

        if (_document is null || _wordWrap)
        {
            return;
        }

        var maxH = GetMaxHorizontalOffset();
        if (maxH <= 1)
        {
            return;
        }

        const double barHeight = 8;
        const double bottomMargin = 2;
        var trackX = textOriginX;
        var trackWidth = Math.Max(0, width - trackX - 4);
        if (trackWidth < 40)
        {
            return;
        }

        var trackY = height - barHeight - bottomMargin;
        var viewWidth = Math.Max(1, width - textOriginX - 16);
        var totalWidth = viewWidth + maxH;
        var thumbWidth = Math.Clamp(trackWidth * (viewWidth / totalWidth), 28, trackWidth);
        var maxThumbTravel = Math.Max(0, trackWidth - thumbWidth);
        var thumbX = trackX + (maxH > 0 ? maxThumbTravel * (_horizontalOffset / maxH) : 0);

        _hScrollTrackRect = new Rect(trackX, trackY - 2, trackWidth, barHeight + 4);
        _hScrollThumbRect = new Rect(thumbX, trackY, thumbWidth, barHeight);

        context.DrawRectangle(_borderBrush!, null, _hScrollThumbRect, 4, 4);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        EnsureBrushes();

        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        // Pozadí editoru.
        context.FillRectangle(_backgroundBrush!, new Rect(0, 0, width, height));

        var gutterWidth = GetGutterWidth();
        var textOriginX = gutterWidth + TextPaddingLeft;

        // Oddělovací linka gutteru.
        context.FillRectangle(_borderBrush!, new Rect(gutterWidth, 0, 1, height));

        if (_document is null)
        {
            return;
        }

        var lineCount = _document.LineCount;
        var firstLine = Math.Clamp(FirstVisibleLine, 0, Math.Max(0, lineCount - 1));
        var lastLine = Math.Min(lineCount - 1, firstLine + VisibleLineCount + 1);

        var (caretLine, caretCol) = _document.GetPosition(_caretOffset);
        var hasSelection = TryGetSelectionRange(out var selStart, out var selEnd);
        var docFilePath = _document.FilePath;
        var fileBreakpoints = _debugService is not null && !string.IsNullOrWhiteSpace(docFilePath)
            ? _debugService.Breakpoints.GetForFile(docFilePath)
            : [];
        var activeFrame = _debugService?.ActiveFrame;
        var executionLineIndex = activeFrame?.Line is > 0 &&
                                 !string.IsNullOrWhiteSpace(docFilePath) &&
                                 string.Equals(activeFrame.FilePath, docFilePath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            ? activeFrame.Line.Value - 1
            : -1;

        // Vykreslení pouze viditelných řádků (virtualizace), s volitelným Word Wrap.
        var maxWrapCols = _wordWrap && _charWidth > 0
            ? Math.Max(10, (int)Math.Floor(Math.Max(0, width - textOriginX - 16) / _charWidth))
            : int.MaxValue;

        _foldHitTargets.Clear();
        _testHitTargets.Clear();
        RefreshFoldingRegions();

        var currentVisualY = GetLineTopY(firstLine) - _verticalOffset;
        for (var lineIndex = firstLine; lineIndex <= lastLine; lineIndex++)
        {
            if (IsLineHiddenByFold(lineIndex))
            {
                continue;
            }
            if (_wordWrap && lineIndex > firstLine && _codeLensLines.Contains(lineIndex))
            {
                currentVisualY += CodeLensHeight;
            }

            var y = _wordWrap ? currentVisualY : GetLineTopY(lineIndex) - _verticalOffset;
            if ((!_wordWrap && y + _lineHeight < 0) || y > height)
            {
                continue;
            }

            // Zvýraznění aktuálního řádku vykonávání v debuggeru (má přednost před běžným řádkem kurzoru).
            if (lineIndex == executionLineIndex)
            {
                context.FillRectangle(_executionLineBrush!, new Rect(gutterWidth + 1, y, Math.Max(0, width - gutterWidth - 1), _lineHeight));
            }
            else if (lineIndex == caretLine && !hasSelection)
            {
                context.FillRectangle(_lineHighlightBrush!, new Rect(gutterWidth + 1, y, Math.Max(0, width - gutterWidth - 1), _lineHeight));
            }

            // Breakpoint ikona v levém sloupci gutteru.
            if (fileBreakpoints.Count > 0)
            {
                var bp = fileBreakpoints.FirstOrDefault(b => b.Line == lineIndex + 1);
                if (bp is not null)
                {
                    var cx = BreakpointColumnWidth * 0.5;
                    var cy = y + _lineHeight * 0.5;
                    var radius = Math.Clamp(_lineHeight * 0.27, 4.5, 6.2);
                    var status = _debugService?.Breakpoints.GetStatus(bp.Id);
                    var isUnverified = _debugService?.State != DebugSessionState.Idle && status is { Verified: false };

                    var fill = !bp.Enabled
                        ? _breakpointDisabledBrush!
                        : bp.IsConditional || bp.IsLogpoint
                            ? _breakpointConditionalBrush!
                            : isUnverified
                                ? _breakpointUnverifiedBrush!
                                : _breakpointBrush!;

                    if (bp.IsLogpoint)
                    {
                        var diamond = new StreamGeometry();
                        using (var g = diamond.Open())
                        {
                            g.BeginFigure(new Point(cx, cy - radius), isFilled: true);
                            g.LineTo(new Point(cx + radius, cy));
                            g.LineTo(new Point(cx, cy + radius));
                            g.LineTo(new Point(cx - radius, cy));
                            g.EndFigure(isClosed: true);
                        }

                        var outlinePen = new Pen(_backgroundBrush!, 1.0);
                        context.DrawGeometry(
                            bp.Enabled && !isUnverified ? fill : null,
                            bp.Enabled && !isUnverified ? outlinePen : new Pen(fill, 1.5),
                            diamond);
                    }
                    else if (isUnverified || !bp.Enabled)
                    {
                        context.DrawEllipse(null, new Pen(fill, 1.6), new Point(cx, cy), radius - 0.5, radius - 0.5);
                    }
                    else
                    {
                        // Ostrý breakpoint s jemným kontrastním okrajem.
                        context.DrawEllipse(fill, new Pen(_backgroundBrush!, 1.0), new Point(cx, cy), radius, radius);
                        if (bp.IsConditional)
                        {
                            var crossPen = new Pen(_backgroundBrush!, 1.4, lineCap: PenLineCap.Round);
                            var half = radius * 0.48;
                            context.DrawLine(crossPen, new Point(cx - half, cy), new Point(cx + half, cy));
                            context.DrawLine(crossPen, new Point(cx, cy - half), new Point(cx, cy + half));
                        }
                    }
                }
            }

            // Šipka aktuálního řádku vykonávání (block arrow ve stylu Visual Studia).
            if (lineIndex == executionLineIndex)
            {
                var cx = BreakpointColumnWidth * 0.5;
                var cy = y + _lineHeight * 0.5;
                var arrow = new StreamGeometry();
                using (var g = arrow.Open())
                {
                    g.BeginFigure(new Point(cx - 5.5, cy - 2.3), isFilled: true);
                    g.LineTo(new Point(cx + 0.2, cy - 2.3));
                    g.LineTo(new Point(cx + 0.2, cy - 4.8));
                    g.LineTo(new Point(cx + 5.8, cy));
                    g.LineTo(new Point(cx + 0.2, cy + 4.8));
                    g.LineTo(new Point(cx + 0.2, cy + 2.3));
                    g.LineTo(new Point(cx - 5.5, cy + 2.3));
                    g.EndFigure(isClosed: true);
                }

                context.DrawGeometry(
                    _executionArrowBrush!,
                    new Pen(_backgroundBrush!, 1.1, lineJoin: PenLineJoin.Round),
                    arrow);
            }

            // Číslo řádku v gutteru.
            var lineNumberStr = (lineIndex + 1).ToString(CultureInfo.InvariantCulture);
            var numberText = new FormattedText(
                lineNumberStr,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                _typeface,
                _fontSize,
                lineIndex == caretLine ? _foregroundBrush! : _gutterForegroundBrush!);

            var numX = gutterWidth - GutterPaddingRight - numberText.Width;
            context.DrawText(numberText, new Point(Math.Max(2, numX), y));

            var lineStartOffset = _document.GetLineStartOffset(lineIndex);
            var lineText = _document.GetLine(lineIndex);
            var lineEndOffset = lineStartOffset + lineText.Length;

            // Výběr textu, text, whitespace, diagnostika a kurzor se ořezávají na oblast textu (nesmí přetékat do gutteru).
            using (context.PushClip(new Rect(gutterWidth + 1, 0, Math.Max(0, width - gutterWidth - 1), height)))
            {
                // Výběr textu na aktuálním řádku.
                if (hasSelection && selEnd > lineStartOffset && selStart <= lineEndOffset)
                {
                    var rStart = Math.Max(selStart, lineStartOffset) - lineStartOffset;
                    var rEnd = Math.Min(selEnd, lineEndOffset) - lineStartOffset;
                    var sx = textOriginX + MeasureColumnX(lineText, lineStartOffset, rStart) - _horizontalOffset;
                    var ex = textOriginX + MeasureColumnX(lineText, lineStartOffset, rEnd) - _horizontalOffset;
                    var sw = Math.Max(selEnd > lineEndOffset ? _charWidth * 0.6 : 0, ex - sx);
                    if (sw > 0)
                    {
                        context.FillRectangle(_selectionBrush!, new Rect(sx, y, sw, _lineHeight));
                    }
                }

                // Text řádku (plain text, s vrstvou HighlightSpanů z pluginů, nebo s Word Wrap).
                var visualRowCount = 1;
                if (lineText.Length > 0)
                {
                    var drawX = textOriginX - _horizontalOffset;
                    if (_wordWrap && lineText.Length > maxWrapCols)
                    {
                        var segStart = 0;
                        var segIndex = 0;
                        while (segStart < lineText.Length)
                        {
                            var segLen = Math.Min(maxWrapCols, lineText.Length - segStart);
                            if (segStart + segLen < lineText.Length)
                            {
                                var breakAt = lineText.LastIndexOfAny([' ', '\t'], segStart + segLen - 1, segLen);
                                if (breakAt > segStart + maxWrapCols / 3)
                                {
                                    segLen = breakAt - segStart + 1;
                                }
                            }

                            var segText = lineText.Substring(segStart, segLen);
                            var segY = y + segIndex * _lineHeight;
                            if (segY <= height)
                            {
                                if (_highlightSpans.Count == 0 && _inlayHints.Count == 0)
                                {
                                    var formatted = new FormattedText(
                                        segText,
                                        CultureInfo.InvariantCulture,
                                        FlowDirection.LeftToRight,
                                        _typeface,
                                        _fontSize,
                                        _foregroundBrush!);
                                    context.DrawText(formatted, new Point(drawX, segY));
                                }
                                else
                                {
                                    DrawHighlightedLine(context, segText, lineStartOffset + segStart, drawX, segY);
                                }

                                if (_showWhitespace && segIndex == 0)
                                {
                                    DrawWhitespaceForLine(context, segText, lineStartOffset, drawX, segY);
                                }
                            }

                            segStart += segLen;
                            segIndex++;
                        }

                        visualRowCount = Math.Max(1, segIndex);
                    }
                    else
                    {
                        if (_highlightSpans.Count == 0 && _inlayHints.Count == 0)
                        {
                            var formatted = new FormattedText(
                                lineText,
                                CultureInfo.InvariantCulture,
                                FlowDirection.LeftToRight,
                                _typeface,
                                _fontSize,
                                _foregroundBrush!);
                            context.DrawText(formatted, new Point(drawX, y));
                        }
                        else
                        {
                            DrawHighlightedLine(context, lineText, lineStartOffset, drawX, y);
                        }

                        if (_showWhitespace)
                        {
                            DrawWhitespaceForLine(context, lineText, lineStartOffset, drawX, y);
                        }
                    }
                }

                if (_wordWrap)
                {
                    currentVisualY += visualRowCount * _lineHeight;
                }

                // Podtržení diagnostiky z pluginů (error/warning/info).
                if (_diagnostics.Count > 0)
                {
                    DrawDiagnosticsForLine(context, lineText, lineStartOffset, lineEndOffset, textOriginX - _horizontalOffset, y + _lineHeight - 2);
                }

                // Code folding chevron (`▾` / `▸`) in gutter.
                if (_foldRegionsByLine.TryGetValue(lineIndex, out var foldRegion))
                {
                    var isFolded = _foldedStartLines.Contains(lineIndex);
                    var chevronRect = new Rect(gutterWidth - 14, y + 1, 10, Math.Max(14, _lineHeight - 2));
                    _foldHitTargets.Add((chevronRect, lineIndex));
                    var chevronFt = new FormattedText(
                        isFolded ? "▸" : "▾",
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        _typeface,
                        Math.Max(9, _fontSize - 3),
                        _gutterForegroundBrush!);
                    context.DrawText(chevronFt, new Point(chevronRect.X, chevronRect.Y + (chevronRect.Height - chevronFt.Height) / 2));

                    if (isFolded)
                    {
                        var endX = textOriginX + MeasurePrefixWidth(lineText, lineText.Length) - _horizontalOffset + 6;
                        var pillFt = new FormattedText(
                            foldRegion.Placeholder,
                            CultureInfo.InvariantCulture,
                            FlowDirection.LeftToRight,
                            _typeface,
                            Math.Max(9, _fontSize - 2),
                            _gutterForegroundBrush!);
                        context.DrawText(pillFt, new Point(endX, y + (_lineHeight - pillFt.Height) / 2));
                    }
                }

                // Test runner gutter `▶` icon on `[Fact]` / `[Theory]` lines.
                var trimmedLine = lineText.TrimStart();
                if (trimmedLine.StartsWith("[Fact", StringComparison.Ordinal) ||
                    trimmedLine.StartsWith("[Theory", StringComparison.Ordinal))
                {
                    var nextIdx = lineIndex + 1;
                    while (nextIdx < _document.LineCount && _document.GetLine(nextIdx).TrimStart().StartsWith('['))
                    {
                        nextIdx++;
                    }

                    var methodLine = nextIdx < _document.LineCount ? _document.GetLine(nextIdx) : string.Empty;
                    var testMatch = System.Text.RegularExpressions.Regex.Match(methodLine, @"\b([A-Za-z_][A-Za-z0-9_]*)\s*\(");
                    if (testMatch.Success)
                    {
                        var playRect = new Rect(2, y + 1, 13, Math.Max(13, _lineHeight - 2));
                        _testHitTargets.Add((playRect, testMatch.Groups[1].Value));
                        var playFt = new FormattedText(
                            "▶",
                            CultureInfo.InvariantCulture,
                            FlowDirection.LeftToRight,
                            _typeface,
                            Math.Max(8, _fontSize - 4),
                            ResolveTokenBrush(HighlightClassifications.String));
                        context.DrawText(playFt, new Point(playRect.X + 2, playRect.Y + (playRect.Height - playFt.Height) / 2));
                    }
                }

                // Word-under-caret occurrence highlight & matching brace highlight.
                var caretWord = GetWordAtCaret();
                if (!string.IsNullOrEmpty(caretWord) && caretWord.Length >= 2)
                {
                    var searchFrom = 0;
                    while ((searchFrom = lineText.IndexOf(caretWord, searchFrom, StringComparison.Ordinal)) >= 0)
                    {
                        var beforeOk = searchFrom == 0 || !IsWordChar(lineText[searchFrom - 1]);
                        var afterIdx = searchFrom + caretWord.Length;
                        var afterOk = afterIdx >= lineText.Length || !IsWordChar(lineText[afterIdx]);
                        if (beforeOk && afterOk)
                        {
                            var wx = textOriginX + MeasurePrefixWidth(lineText, searchFrom) - _horizontalOffset;
                            var ww = MeasurePrefixWidth(lineText, afterIdx) - MeasurePrefixWidth(lineText, searchFrom);
                            context.DrawRectangle(new SolidColorBrush((_accentBrush as ISolidColorBrush)?.Color ?? Colors.Gray, 0.32), null, new Rect(wx, y + 1, ww, Math.Max(2, _lineHeight - 2)), 2, 2);
                        }

                        searchFrom = afterIdx;
                    }
                }

                // Inline Git blame ghost text at end of caret line.
                if (lineIndex == caretLine && _blameLine == lineIndex + 1 && !string.IsNullOrWhiteSpace(_blameGhostText))
                {
                    var blameX = textOriginX + MeasurePrefixWidth(lineText, lineText.Length) - _horizontalOffset + 24;
                    var blameFt = new FormattedText(
                        _blameGhostText,
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        _typeface,
                        Math.Max(9, _fontSize - 2),
                        new SolidColorBrush((_gutterForegroundBrush as ISolidColorBrush)?.Color ?? Colors.Gray, 0.65));
                    context.DrawText(blameFt, new Point(blameX, y + (_lineHeight - blameFt.Height) / 2));
                }

                // Git gutter diff bar (added / modified / deleted).
                if (_gitLineChanges.TryGetValue(lineIndex, out var gitKind))
                {
                    var barBrush = gitKind switch
                    {
                        LineChangeKind.Added => ResolveTokenBrush(HighlightClassifications.String),
                        LineChangeKind.Deleted => _errorBrush!,
                        _ => _infoBrush!
                    };
                    var barY = gitKind == LineChangeKind.Deleted ? y + _lineHeight - 2 : y + 1;
                    var barH = gitKind == LineChangeKind.Deleted ? 2 : Math.Max(2, _lineHeight - 2);
                    context.FillRectangle(barBrush, new Rect(gutterWidth - 4, barY, 3, barH));
                }

                // Vector lightbulb icon in gutter on the caret line when diagnostics exist.
                if (lineIndex == caretLine && _diagnostics.Any(d => d.Start >= lineStartOffset && d.Start <= lineEndOffset))
                {
                    var bulbRect = new Rect(1, y + 1, 15, Math.Max(15, _lineHeight - 2));
                    _lightbulbHitRect = bulbRect;
                    var cx = bulbRect.X + bulbRect.Width / 2;
                    var cy = bulbRect.Y + bulbRect.Height / 2 - 1;
                    context.DrawEllipse(null, new Pen(_warningBrush!, 1.3), new Point(cx, cy), 4.2, 4.2);
                    context.DrawLine(new Pen(_warningBrush!, 1.3), new Point(cx - 2.2, cy + 5.2), new Point(cx + 2.2, cy + 5.2));
                    context.DrawLine(new Pen(_warningBrush!, 1.3), new Point(cx - 1.5, cy + 7.0), new Point(cx + 1.5, cy + 7.0));
                }

                // Blikající kurzor.
                if (IsFocused && _caretVisible && lineIndex == caretLine)
                {
                    var caretX = textOriginX + MeasureColumnX(lineText, lineStartOffset, caretCol) - _horizontalOffset;
                    if (caretX >= gutterWidth)
                    {
                        context.FillRectangle(_cursorBrush!, new Rect(caretX, y + 1, 1.5, Math.Max(2, _lineHeight - 2)));
                    }
                }
            }
        }

        // CodeLens odkazy nad deklaracemi (např. "Show implementations" nad metodami v interfacu).
        DrawCodeLensItems(context, textOriginX, gutterWidth, width, height);

        // Vodorovný scrollbar (jen když není zapnutý Word Wrap).
        DrawHorizontalScrollbar(context, width, height, textOriginX);

        // Volitelné overlay popup komponenty (plněné pluginy).
        if (_completionItems.Count > 0)
        {
            var caretLineStart = _document.GetLineStartOffset(caretLine);
            var caretLineText = _document.GetLine(caretLine);
            DrawCompletionPopup(context, textOriginX + MeasureColumnX(caretLineText, caretLineStart, caretCol) - _horizontalOffset, GetLineTopY(caretLine) + _lineHeight - _verticalOffset);
        }

        if (_signatureHelp is not null && !string.IsNullOrWhiteSpace(_signatureHelp.Signature))
        {
            var caretLineStart = _document.GetLineStartOffset(caretLine);
            var caretLineText = _document.GetLine(caretLine);
            DrawSignatureHelpPopup(
                context,
                _signatureHelp,
                textOriginX + MeasureColumnX(caretLineText, caretLineStart, caretCol) - _horizontalOffset,
                GetLineTopY(caretLine) - _verticalOffset);
        }

        // Sticky Scroll header: pin nearest enclosing namespace/class line when scrolled past it.
        if (firstLine > 2 && _document.LineCount > 0)
        {
            if (FindStickyHeaderLine(firstLine) is { } stickyLine)
            {
                var stickyRect = new Rect(gutterWidth + 1, 0, Math.Max(0, width - gutterWidth - 1), _lineHeight);
                context.FillRectangle(_lineHighlightBrush!, stickyRect);
                context.DrawLine(new Pen(_borderBrush!, 1), new Point(gutterWidth + 1, _lineHeight), new Point(width, _lineHeight));
                var stickyFt = new FormattedText(
                    _document.GetLine(stickyLine).TrimEnd(),
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    _typeface,
                    _fontSize,
                    _gutterForegroundBrush!);
                context.DrawText(stickyFt, new Point(textOriginX - _horizontalOffset, (_lineHeight - stickyFt.Height) / 2));
            }
        }

        // Draw secondary multi-cursor carets.
        if (IsFocused && _caretVisible && _multiCursor.HasExtraCarets)
        {
            foreach (var extra in _multiCursor.ExtraCarets)
            {
                var (exLine, exCol) = _document.GetPosition(Math.Clamp(extra, 0, _document.Length));
                var exY = GetLineTopY(exLine) - _verticalOffset;
                var exX = textOriginX + MeasureColumnX(_document.GetLine(exLine), _document.GetLineStartOffset(exLine), exCol) - _horizontalOffset;
                if (exX >= gutterWidth && exY + _lineHeight >= 0 && exY <= Bounds.Height)
                {
                    context.FillRectangle(_cursorBrush!, new Rect(exX, exY + 1, 1.5, Math.Max(2, _lineHeight - 2)));
                }
            }
        }

        if (_codeActions.Count > 0)
        {
            var caretLineStart = _document.GetLineStartOffset(caretLine);
            var caretLineText = _document.GetLine(caretLine);
            DrawCodeActionsPopup(
                context,
                textOriginX + MeasureColumnX(caretLineText, caretLineStart, caretCol) - _horizontalOffset,
                GetLineTopY(caretLine) + _lineHeight - _verticalOffset);
        }

        if (!string.IsNullOrWhiteSpace(_hoverTipText))
        {
            DrawHoverTip(context, _hoverTipText, _hoverTipPosition);
        }
    }

    private void DrawHighlightedLine(DrawingContext context, string lineText, int lineStartOffset, double drawX, double y)
    {
        var lineEndOffset = lineStartOffset + lineText.Length;
        var currentLocal = 0;
        var cursorX = drawX;

        // Nasbíráme inlay hinty patřící na tento řádek (typicky 0–2 položky).
        List<(int LocalPos, InlayHint Hint)>? lineHints = null;
        if (_inlayHints.Count > 0)
        {
            foreach (var hint in _inlayHints)
            {
                if (hint.Position > lineEndOffset)
                {
                    break;
                }

                if (hint.Position >= lineStartOffset && !string.IsNullOrEmpty(hint.Label))
                {
                    lineHints ??= [];
                    lineHints.Add((hint.Position - lineStartOffset, hint));
                }
            }
        }

        var nextHintIndex = 0;

        void DrawTextWithHints(int fromLocal, int toLocal, IBrush brush)
        {
            while (nextHintIndex < (lineHints?.Count ?? 0) && lineHints![nextHintIndex].LocalPos <= toLocal)
            {
                var (hintLocal, hint) = lineHints[nextHintIndex];
                if (hintLocal > fromLocal)
                {
                    var part = CreateFormattedText(lineText[fromLocal..hintLocal], brush);
                    context.DrawText(part, new Point(cursorX, y));
                    cursorX += part.WidthIncludingTrailingWhitespace;
                    fromLocal = hintLocal;
                }

                cursorX += DrawInlayHint(context, hint, cursorX, y);
                nextHintIndex++;
            }

            if (toLocal > fromLocal)
            {
                var part = CreateFormattedText(lineText[fromLocal..toLocal], brush);
                context.DrawText(part, new Point(cursorX, y));
                cursorX += part.WidthIncludingTrailingWhitespace;
            }
        }

        foreach (var span in _highlightSpans)
        {
            var spanStart = span.Start;
            if (spanStart >= lineEndOffset)
            {
                break;
            }

            var spanEnd = span.Start + span.Length;
            if (spanEnd <= lineStartOffset)
            {
                continue;
            }

            var localStart = Math.Max(currentLocal, spanStart - lineStartOffset);
            var localEnd = Math.Min(lineText.Length, spanEnd - lineStartOffset);
            if (localEnd <= localStart)
            {
                continue;
            }

            if (localStart > currentLocal)
            {
                DrawTextWithHints(currentLocal, localStart, _foregroundBrush!);
            }

            DrawTextWithHints(localStart, localEnd, ResolveTokenBrush(span.Classification));
            currentLocal = localEnd;
        }

        if (currentLocal < lineText.Length || nextHintIndex < (lineHints?.Count ?? 0))
        {
            DrawTextWithHints(currentLocal, lineText.Length, _foregroundBrush!);
        }
    }

    private FormattedText CreateInlayHintText(InlayHint hint) =>
        new(
            hint.Label,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            _typeface,
            Math.Max(9, _fontSize - 2),
            ResolveTokenBrush(HighlightClassifications.Type));

    private double MeasureInlayHintSlotWidth(InlayHint hint)
    {
        var ft = CreateInlayHintText(hint);
        return 4 + ft.Width + 10 + 1;
    }

    private double DrawInlayHint(DrawingContext context, InlayHint hint, double x, double y)
    {
        var ft = CreateInlayHintText(hint);
        var typeBrush = ResolveTokenBrush(HighlightClassifications.Type);
        var pillWidth = ft.Width + 10;
        var pillHeight = Math.Max(14, ft.Height + 2);
        var pillX = x + 4;
        var pillY = y + (_lineHeight - pillHeight) / 2;

        var pillBg = typeBrush is ISolidColorBrush solid
            ? new SolidColorBrush(solid.Color, 0.14)
            : _accentBrush!;
        var pillBorder = typeBrush is ISolidColorBrush solidBorder
            ? new Pen(new SolidColorBrush(solidBorder.Color, 0.35), 0.75)
            : new Pen(_borderBrush!, 0.75);

        context.DrawRectangle(pillBg, pillBorder, new Rect(pillX, pillY, pillWidth, pillHeight), 3.5, 3.5);
        context.DrawText(ft, new Point(pillX + 5, pillY + (pillHeight - ft.Height) / 2));
        return 4 + pillWidth + 1;
    }

    private string? GetWordAtCaret()
    {
        if (_document is null || _document.Length == 0)
        {
            return null;
        }

        var pos = Math.Clamp(_caretOffset, 0, _document.Length - 1);
        var (lineIdx, col) = _document.GetPosition(pos);
        var line = _document.GetLine(lineIdx);
        if (col >= line.Length && col > 0)
        {
            col--;
        }

        if (col >= line.Length || !IsWordChar(line[col]))
        {
            return null;
        }

        var start = col;
        while (start > 0 && IsWordChar(line[start - 1])) start--;
        var end = col;
        while (end < line.Length && IsWordChar(line[end])) end++;
        return end > start ? line[start..end] : null;
    }

    private int? FindStickyHeaderLine(int firstVisibleLine)
    {
        if (_document is null)
        {
            return null;
        }

        for (var i = Math.Min(firstVisibleLine - 1, _document.LineCount - 1); i >= 0; i--)
        {
            var trimmed = _document.GetLine(i).TrimStart();
            if (trimmed.StartsWith("public class ", StringComparison.Ordinal) ||
                trimmed.StartsWith("internal class ", StringComparison.Ordinal) ||
                trimmed.StartsWith("sealed class ", StringComparison.Ordinal) ||
                trimmed.StartsWith("private class ", StringComparison.Ordinal) ||
                trimmed.StartsWith("public record ", StringComparison.Ordinal) ||
                trimmed.StartsWith("public interface ", StringComparison.Ordinal) ||
                trimmed.StartsWith("public struct ", StringComparison.Ordinal) ||
                trimmed.StartsWith("class ", StringComparison.Ordinal) ||
                trimmed.StartsWith("namespace ", StringComparison.Ordinal))
            {
                return i;
            }
        }

        return null;
    }

    private void DrawDiagnosticsForLine(DrawingContext context, string lineText, int lineStartOffset, int lineEndOffset, double originX, double baselineY)
    {
        foreach (var diag in _diagnostics)
        {
            var diagEnd = diag.Start + Math.Max(1, diag.Length);
            if (diagEnd <= lineStartOffset || diag.Start > lineEndOffset)
            {
                continue;
            }

            var localStart = Math.Max(0, diag.Start - lineStartOffset);
            var localEnd = Math.Min(lineEndOffset - lineStartOffset, diagEnd - lineStartOffset);
            var x1 = originX + MeasurePrefixWidth(lineText, localStart);
            var x2 = Math.Max(x1 + _charWidth * 0.6, originX + MeasurePrefixWidth(lineText, localEnd));

            var brush = diag.Severity switch
            {
                DiagnosticSeverity.Error => _errorBrush!,
                DiagnosticSeverity.Warning => _warningBrush!,
                _ => _infoBrush!
            };

            if (diag.IsFaded)
            {
                if (_backgroundBrush is ISolidColorBrush bgSolid)
                {
                    var fadeOverlay = new SolidColorBrush(bgSolid.Color, 0.52);
                    var topY = baselineY - _lineHeight + 2;
                    context.FillRectangle(fadeOverlay, new Rect(x1, topY, x2 - x1, _lineHeight));
                }

                continue;
            }

            if (diag.Severity == DiagnosticSeverity.Info)
            {
                context.DrawLine(new Pen(brush, 1.0, DashStyle.Dot), new Point(x1, baselineY), new Point(x2, baselineY));
            }
            else
            {
                DrawSquiggle(context, brush, x1, x2, baselineY);
            }
        }
    }

    private static void DrawSquiggle(DrawingContext context, IBrush brush, double x1, double x2, double baselineY)
    {
        const double step = 3.0;
        const double amplitude = 1.6;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(x1, baselineY), isFilled: false);
            var x = x1;
            var up = true;
            while (x < x2)
            {
                var nextX = Math.Min(x2, x + step);
                var y = up ? baselineY - amplitude : baselineY + amplitude;
                ctx.LineTo(new Point(nextX, y));
                x = nextX;
                up = !up;
            }
        }

        context.DrawGeometry(null, new Pen(brush, 1.2), geometry);
    }

    private void DrawCompletionPopup(DrawingContext context, double anchorX, double anchorY)
    {
        const double popupWidth = 320;
        const int maxVisible = 8;
        const double itemHeight = 24;
        const double iconSize = 15;
        var count = Math.Min(maxVisible, _completionItems.Count);
        var popupHeight = count * itemHeight + 8;

        var x = Math.Clamp(anchorX, 4, Math.Max(4, Bounds.Width - popupWidth - 4));
        var y = anchorY + popupHeight > Bounds.Height
            ? Math.Max(4, anchorY - _lineHeight - popupHeight)
            : anchorY;

        var rect = new Rect(x, y, popupWidth, popupHeight);
        _completionPopupRect = rect;
        context.DrawRectangle(_popoverBrush!, new Pen(_borderBrush!, 1), rect, 6, 6);

        var hasScrollbar = _completionItems.Count > maxVisible;
        var scrollbarReserve = hasScrollbar ? 10 : 0;
        var itemRight = x + popupWidth - scrollbarReserve;
        var maxScroll = Math.Max(0, _completionItems.Count - maxVisible);
        _completionScrollOffset = Math.Clamp(_completionScrollOffset, 0, maxScroll);
        var fontSize = Math.Max(10, _fontSize - 1);

        for (var i = 0; i < count; i++)
        {
            var itemIndex = _completionScrollOffset + i;
            var item = _completionItems[itemIndex];
            var iy = y + 4 + i * itemHeight;
            if (itemIndex == _selectedCompletionIndex)
            {
                context.DrawRectangle(_accentBrush!, null, new Rect(x + 4, iy, itemRight - x - 8, itemHeight), 4, 4);
            }

            // Ikona druhu položky podle sémantického tokenu motivu.
            var (glyph, iconBrush) = ResolveCompletionIcon(item.Detail);
            var iconRect = new Rect(x + 10, iy + (itemHeight - iconSize) / 2, iconSize, iconSize);
            var badgeBg = iconBrush is ISolidColorBrush solid
                ? new SolidColorBrush(solid.Color, 0.16)
                : _accentBrush!;
            context.DrawRectangle(badgeBg, new Pen(iconBrush, 0.75), iconRect, 3.5, 3.5);

            var glyphText = new FormattedText(
                glyph,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(_typeface.FontFamily, FontStyle.Normal, FontWeight.SemiBold),
                Math.Max(8.5, fontSize - 3),
                iconBrush);
            context.DrawText(
                glyphText,
                new Point(
                    iconRect.X + (iconSize - glyphText.Width) / 2,
                    iconRect.Y + (iconSize - glyphText.Height) / 2));

            var labelX = iconRect.Right + 8;
            var ft = new FormattedText(
                item.Label,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                _typeface,
                fontSize,
                _popoverForegroundBrush!);
            context.DrawText(ft, new Point(labelX, iy + (itemHeight - ft.Height) / 2));

            if (!string.IsNullOrWhiteSpace(item.Detail))
            {
                var detailText = new FormattedText(
                    item.Detail,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    _typeface,
                    Math.Max(9, fontSize - 1),
                    _gutterForegroundBrush!);
                var detailX = itemRight - detailText.Width - 10;
                if (detailX > labelX + 12 + ft.Width)
                {
                    context.DrawText(detailText, new Point(detailX, iy + (itemHeight - detailText.Height) / 2));
                }
            }
        }

        if (hasScrollbar)
        {
            const double trackWidth = 4;
            var trackHeight = popupHeight - 12;
            var trackX = x + popupWidth - trackWidth - 4;
            var trackY = y + 6;
            context.DrawRectangle(_borderBrush!, null, new Rect(trackX, trackY, trackWidth, trackHeight), 2, 2);

            var thumbHeight = Math.Max(18, trackHeight * maxVisible / _completionItems.Count);
            var thumbY = maxScroll > 0
                ? trackY + (trackHeight - thumbHeight) * _completionScrollOffset / maxScroll
                : trackY;
            context.DrawRectangle(_gutterForegroundBrush!, null, new Rect(trackX, thumbY, trackWidth, thumbHeight), 2, 2);
        }
    }

    private (string Glyph, IBrush Brush) ResolveCompletionIcon(string? detail) => detail?.ToLowerInvariant() switch
    {
        "method" => ("M", ResolveTokenBrush(HighlightClassifications.Method)),
        "property" => ("P", _infoBrush!),
        "field" => ("F", _infoBrush!),
        "event" => ("E", ResolveTokenBrush(HighlightClassifications.Number)),
        "local" or "parameter" => ("v", ResolveTokenBrush(HighlightClassifications.String)),
        "class" => ("C", ResolveTokenBrush(HighlightClassifications.Type)),
        "interface" => ("I", ResolveTokenBrush(HighlightClassifications.Type)),
        "struct" or "record" => ("S", ResolveTokenBrush(HighlightClassifications.Type)),
        "enum" => ("E", ResolveTokenBrush(HighlightClassifications.Number)),
        "delegate" => ("D", ResolveTokenBrush(HighlightClassifications.Type)),
        "namespace" => ("N", _gutterForegroundBrush!),
        "keyword" => ("K", ResolveTokenBrush(HighlightClassifications.Keyword)),
        _ => ("•", _gutterForegroundBrush!)
    };

    private void DrawSignatureHelpPopup(DrawingContext context, SignatureHelpResult help, double anchorX, double lineTopY)
    {
        var hasOverloads = help.Overloads is { Count: > 1 };
        var sig = help.Overloads is { Count: > 0 }
            ? help.Overloads[Math.Clamp(_activeSignatureOverloadIndex, 0, help.Overloads.Count - 1)]
            : help.Signature;
        var fontSize = Math.Max(10, _fontSize - 1);
        var openParen = sig.IndexOf('(');
        var closeParen = openParen >= 0 ? sig.LastIndexOf(')') : -1;

        var segments = new List<(string Text, bool IsActive, IBrush Brush)>();
        if (hasOverloads)
        {
            segments.Add(($"▲ {_activeSignatureOverloadIndex + 1}/{help.Overloads!.Count} ▼  ", false, _gutterForegroundBrush!));
        }

        if (openParen >= 0 && closeParen > openParen)
        {
            segments.Add((sig[..(openParen + 1)], false, _popoverForegroundBrush!));
            var paramBody = sig[(openParen + 1)..closeParen];
            if (paramBody.Length > 0)
            {
                var parameters = SplitTopLevelParameters(paramBody);
                for (var i = 0; i < parameters.Count; i++)
                {
                    if (i > 0)
                    {
                        segments.Add((", ", false, _gutterForegroundBrush!));
                    }

                    var isActive = i == help.ActiveParameter;
                    segments.Add((parameters[i], isActive, isActive ? ResolveTokenBrush(HighlightClassifications.Method) : _popoverForegroundBrush!));
                }
            }

            segments.Add((sig[closeParen..], false, _gutterForegroundBrush!));
        }
        else
        {
            segments.Add((sig, false, _popoverForegroundBrush!));
        }

        var boldTypeface = new Typeface(_typeface.FontFamily, FontStyle.Normal, FontWeight.SemiBold);
        var formatted = new List<FormattedText>(segments.Count);
        double totalWidth = 0;
        double maxHeight = 0;
        foreach (var (text, isActive, brush) in segments)
        {
            var ft = new FormattedText(
                text,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                isActive ? boldTypeface : _typeface,
                fontSize,
                brush);
            formatted.Add(ft);
            totalWidth += ft.WidthIncludingTrailingWhitespace;
            maxHeight = Math.Max(maxHeight, ft.Height);
        }

        var boxWidth = totalWidth + 20;
        var boxHeight = maxHeight + 10;
        var x = Math.Clamp(anchorX, 4, Math.Max(4, Bounds.Width - boxWidth - 4));
        var y = lineTopY - boxHeight - 4;
        if (y < 4)
        {
            y = lineTopY + _lineHeight + 4;
        }

        context.DrawRectangle(_popoverBrush!, new Pen(_borderBrush!, 1), new Rect(x, y, boxWidth, boxHeight), 6, 6);

        var drawX = x + 10;
        var drawY = y + (boxHeight - maxHeight) / 2;
        foreach (var ft in formatted)
        {
            context.DrawText(ft, new Point(drawX, drawY));
            drawX += ft.WidthIncludingTrailingWhitespace;
        }
    }

    private static List<string> SplitTopLevelParameters(string paramList)
    {
        var result = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < paramList.Length; i++)
        {
            switch (paramList[i])
            {
                case '<' or '(' or '[':
                    depth++;
                    break;
                case '>' or ')' or ']':
                    depth = Math.Max(0, depth - 1);
                    break;
                case ',' when depth == 0:
                    result.Add(paramList[start..i].Trim());
                    start = i + 1;
                    break;
            }
        }

        if (start < paramList.Length)
        {
            result.Add(paramList[start..].Trim());
        }

        return result;
    }

    private void DrawCodeActionsPopup(DrawingContext context, double anchorX, double anchorY)
    {
        const int maxVisible = 10;
        const double itemHeight = 24;
        var count = Math.Min(maxVisible, _codeActions.Count);
        var fontSize = Math.Max(10, _fontSize - 1);

        var formattedItems = new List<FormattedText>(count);
        var scopeLabels = new List<FormattedText?>(count);
        var scopeFontSize = Math.Max(9, fontSize - 1);
        var maxTextWidth = 180.0;
        for (var i = 0; i < count; i++)
        {
            var action = _codeActions[i];
            var ft = new FormattedText(
                action.Title,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                _typeface,
                fontSize,
                _popoverForegroundBrush!);
            formattedItems.Add(ft);

            FormattedText? scopeFt = null;
            var scopeTag = action.Scope switch
            {
                CodeActionScope.File => "In File",
                CodeActionScope.Project => "In Project",
                CodeActionScope.Solution => "In Solution",
                _ => null
            };
            if (scopeTag is not null)
            {
                scopeFt = new FormattedText(
                    scopeTag,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    _typeface,
                    scopeFontSize,
                    _gutterForegroundBrush ?? _popoverForegroundBrush!);
            }

            scopeLabels.Add(scopeFt);
            var rowWidth = ft.Width + (scopeFt is not null ? scopeFt.Width + 24 : 0);
            if (rowWidth > maxTextWidth)
            {
                maxTextWidth = rowWidth;
            }
        }

        var popupWidth = Math.Clamp(maxTextWidth + 48, 260, Math.Max(260, Bounds.Width - 16));
        var popupHeight = count * itemHeight + 8;

        var x = Math.Clamp(anchorX, 4, Math.Max(4, Bounds.Width - popupWidth - 4));
        var y = anchorY + popupHeight > Bounds.Height
            ? Math.Max(4, anchorY - _lineHeight - popupHeight)
            : anchorY;

        context.DrawRectangle(_popoverBrush!, new Pen(_borderBrush!, 1), new Rect(x, y, popupWidth, popupHeight), 6, 6);

        var badgeTypeface = new Typeface(_typeface.FontFamily, FontStyle.Normal, FontWeight.SemiBold);
        var badgeBrush = ResolveTokenBrush(HighlightClassifications.Keyword);

        for (var i = 0; i < count; i++)
        {
            var action = _codeActions[i];
            var iy = y + 4 + i * itemHeight;
            if (i == _selectedCodeActionIndex)
            {
                context.DrawRectangle(_accentBrush!, null, new Rect(x + 4, iy, popupWidth - 8, itemHeight), 4, 4);
            }

            var glyph = action.Category switch
            {
                CodeActionCategory.Generate => "✦",
                CodeActionCategory.Refactoring => "⇄",
                _ => action.Title.StartsWith("using ", StringComparison.Ordinal) ||
                     action.Title.StartsWith("@using ", StringComparison.Ordinal) ||
                     action.Title.StartsWith("Add missing usings", StringComparison.Ordinal)
                    ? "+"
                    : "›"
            };
            var badgeText = new FormattedText(
                glyph,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                badgeTypeface,
                fontSize,
                badgeBrush);
            context.DrawText(badgeText, new Point(x + 12, iy + (itemHeight - badgeText.Height) / 2));

            var ft = formattedItems[i];
            context.DrawText(ft, new Point(x + 28, iy + (itemHeight - ft.Height) / 2));

            if (scopeLabels[i] is { } scopeFt)
            {
                context.DrawText(scopeFt, new Point(x + popupWidth - scopeFt.Width - 12, iy + (itemHeight - scopeFt.Height) / 2));
            }
        }
    }

    private void DrawHoverTip(DrawingContext context, string text, Point position)
    {
        var ft = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            _typeface,
            Math.Max(10, _fontSize - 1),
            _popoverForegroundBrush!)
        {
            MaxTextWidth = 360
        };

        var width = ft.Width + 16;
        var height = ft.Height + 12;
        var x = Math.Clamp(position.X, 4, Math.Max(4, Bounds.Width - width - 4));
        var y = Math.Clamp(position.Y - height - 6, 4, Math.Max(4, Bounds.Height - height - 4));

        var rect = new Rect(x, y, width, height);
        context.DrawRectangle(_popoverBrush!, new Pen(_borderBrush!, 1), rect, 6, 6);
        context.DrawText(ft, new Point(x + 8, y + 6));
    }

    private FormattedText CreateFormattedText(string text, IBrush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, _fontSize, brush);

    private double MeasurePrefixWidth(string lineText, int column)
    {
        if (column <= 0 || lineText.Length == 0)
        {
            return 0;
        }

        var clamped = Math.Min(column, lineText.Length);
        return CreateFormattedText(lineText[..clamped], _foregroundBrush ?? Brushes.White).WidthIncludingTrailingWhitespace;
    }

    private double MeasureColumnX(string lineText, int lineStartOffset, int column)
    {
        var x = MeasurePrefixWidth(lineText, column);
        if (_inlayHints.Count == 0 || column <= 0)
        {
            return x;
        }

        var targetOffset = lineStartOffset + Math.Min(column, lineText.Length);
        foreach (var hint in _inlayHints)
        {
            if (hint.Position >= targetOffset)
            {
                break;
            }

            if (hint.Position >= lineStartOffset && !string.IsNullOrEmpty(hint.Label))
            {
                x += MeasureInlayHintSlotWidth(hint);
            }
        }

        return x;
    }

    private int FindColumnAtX(string lineText, int lineStartOffset, double relativeX)
    {
        if (relativeX <= 0 || lineText.Length == 0)
        {
            return 0;
        }

        var low = 0;
        var high = lineText.Length;
        while (low < high)
        {
            var mid = (low + high) / 2;
            if (MeasureColumnX(lineText, lineStartOffset, mid) < relativeX)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        if (low == 0)
        {
            return 0;
        }

        var prevWidth = MeasureColumnX(lineText, lineStartOffset, low - 1);
        var currWidth = MeasureColumnX(lineText, lineStartOffset, low);
        return (relativeX - prevWidth) <= (currWidth - relativeX) ? low - 1 : low;
    }

    protected override void OnGotFocus(GotFocusEventArgs e)
    {
        base.OnGotFocus(e);
        _caretVisible = true;
        _caretBlinkTimer.Start();
        InvalidateVisual();
    }

    protected override void OnLostFocus(RoutedEventArgs e)
    {
        base.OnLostFocus(e);
        _caretBlinkTimer.Stop();
        _caretVisible = false;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();

        if (_document is null)
        {
            return;
        }

        var point = e.GetPosition(this);
        HideDataTip();

        // Kliknutí na CodeLens odkaz (např. "Show implementations" / "Show usages").
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && _codeLensHitTargets.Count > 0)
        {
            foreach (var (bounds, lens, _) in _codeLensHitTargets)
            {
                if (bounds.Contains(point))
                {
                    _caretOffset = Math.Clamp(lens.TargetOffset, 0, _document.Length);
                    _selectionAnchor = -1;
                    ResetCaretBlink();
                    EmitCaretPosition();
                    InvalidateVisual();
                    if (lens.Action == CodeLensAction.References)
                    {
                        ReferencesRequested?.Invoke(this, (_document, lens.TargetOffset));
                    }
                    else
                    {
                        ImplementationsRequested?.Invoke(this, (_document, lens.TargetOffset));
                    }

                    e.Handled = true;
                    return;
                }
            }
        }

        if (!_wordWrap && _hScrollTrackRect.Width > 0 && _hScrollTrackRect.Contains(point))
        {
            var maxH = GetMaxHorizontalOffset();
            if (_hScrollThumbRect.Contains(point))
            {
                _isDraggingHorizontalScrollbar = true;
                _hScrollDragStartX = point.X;
                _hScrollDragStartOffset = _horizontalOffset;
                e.Pointer.Capture(this);
            }
            else if (maxH > 0)
            {
                var ratio = Math.Clamp((point.X - _hScrollTrackRect.X - _hScrollThumbRect.Width * 0.5) / Math.Max(1, _hScrollTrackRect.Width - _hScrollThumbRect.Width), 0, 1);
                _horizontalOffset = ratio * maxH;
                ClampScrollOffsets();
                EmitViewportChanged();
                InvalidateVisual();
            }

            e.Handled = true;
            return;
        }

        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            foreach (var (bounds, testName) in _testHitTargets)
            {
                if (bounds.Contains(point))
                {
                    TestRunRequested?.Invoke(this, testName);
                    e.Handled = true;
                    return;
                }
            }

            foreach (var (bounds, startLine) in _foldHitTargets)
            {
                if (bounds.Contains(point))
                {
                    if (!_foldedStartLines.Remove(startLine))
                    {
                        _foldedStartLines.Add(startLine);
                    }

                    InvalidateVisual();
                    e.Handled = true;
                    return;
                }
            }
        }

        if (_lightbulbHitRect.Width > 0 && _lightbulbHitRect.Contains(point) &&
            e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            TriggerCodeActions();
            e.Handled = true;
            return;
        }

        if (point.X <= BreakpointColumnWidth && _debugService is not null && !string.IsNullOrWhiteSpace(_document.FilePath))
        {
            var clickedLine = GetLineIndexFromDocumentY(point.Y + _verticalOffset) + 1;
            _debugService.Breakpoints.ToggleBreakpoint(_document.FilePath, clickedLine);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        var offset = HitTestOffset(point);

        // Right-click opens the context menu: preserve existing selection and do not start drag-selection.
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
        {
            if (!TryGetSelectionRange(out var selStart, out var selEnd) || offset < selStart || offset > selEnd)
            {
                _caretOffset = offset;
                _selectionAnchor = -1;
                ResetCaretBlink();
                EmitCaretPosition();
                InvalidateVisual();
            }

            return;
        }

        if (e.ClickCount >= 2)
        {
            SelectWordAt(offset);
            e.Handled = true;
            return;
        }

        // Ctrl+Click / Cmd+Click: přejít na definici symbolu (otevře cílový soubor v novém tabu).
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta)))
        {
            _caretOffset = offset;
            _selectionAnchor = -1;
            ResetCaretBlink();
            EmitCaretPosition();
            InvalidateVisual();
            DefinitionRequested?.Invoke(this, (_document, offset));
            e.Handled = true;
            return;
        }

        // Alt+Click adds a secondary cursor for multi-cursor editing.
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            e.KeyModifiers.HasFlag(KeyModifiers.Alt) &&
            !e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            _multiCursor.AddCaret(offset);
            ResetCaretBlink();
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        var extendSelection = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (extendSelection)
        {
            if (_selectionAnchor < 0)
            {
                _selectionAnchor = _caretOffset;
            }
        }
        else
        {
            _selectionAnchor = offset;
        }

        _caretOffset = offset;
        _isDraggingSelection = true;
        e.Pointer.Capture(this);
        ResetCaretBlink();
        EmitCaretPosition();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_document is null)
        {
            return;
        }

        var point = e.GetPosition(this);
        if (_isDraggingHorizontalScrollbar)
        {
            Cursor = HandCursor;
            var maxH = GetMaxHorizontalOffset();
            var travel = Math.Max(1, _hScrollTrackRect.Width - _hScrollThumbRect.Width);
            var dx = point.X - _hScrollDragStartX;
            _horizontalOffset = Math.Clamp(_hScrollDragStartOffset + (dx / travel) * maxH, 0, maxH);
            EmitViewportChanged();
            InvalidateVisual();
            return;
        }

        if (!_wordWrap && _hScrollTrackRect.Width > 0 && _hScrollTrackRect.Contains(point))
        {
            Cursor = HandCursor;
            HideHoverTip();
            HideDataTip();
            return;
        }

        // Hover nad CodeLens odkazem.
        var newHoveredLens = -1;
        foreach (var (bounds, _, idx) in _codeLensHitTargets)
        {
            if (bounds.Contains(point))
            {
                newHoveredLens = idx;
                break;
            }
        }

        if (newHoveredLens != _hoveredCodeLensIndex)
        {
            _hoveredCodeLensIndex = newHoveredLens;
            InvalidateVisual();
        }

        if (newHoveredLens >= 0)
        {
            Cursor = HandCursor;
            HideHoverTip();
            return;
        }

        Cursor = IbeamCursor;

        if (!_isDraggingSelection)
        {
            if (_debugService?.State == DebugSessionState.Paused)
            {
                ScheduleDataTip(point);
            }
            else
            {
                UpdateDiagnosticHoverTip(point);
            }

            return;
        }

        HideDataTip();

        _caretOffset = HitTestOffset(point);
        HideCompletion();
        HideSignatureHelp();
        HideCodeActions();
        HideHoverTip();
        EnsureCaretVisible();
        EmitCaretPosition();
        InvalidateVisual();
    }

    private void UpdateDiagnosticHoverTip(Point point)
    {
        if (_diagnostics.Count == 0 || _document is null)
        {
            HideHoverTip();
            return;
        }

        var offset = HitTestOffset(point);
        var matching = _diagnostics
            .Where(d =>
            {
                var end = d.Start + Math.Max(1, d.Length);
                return offset >= d.Start && offset <= end;
            })
            .OrderByDescending(d => d.Severity)
            .Take(4)
            .ToList();

        if (matching.Count == 0)
        {
            HideHoverTip();
            return;
        }

        var text = string.Join('\n', matching.Select(d => $"{d.Id}: {d.Message}"));
        if (!string.Equals(_hoverTipText, text, StringComparison.Ordinal))
        {
            ShowHoverTip(text, new Point(point.X + 10, point.Y + 18));
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_isDraggingHorizontalScrollbar)
        {
            _isDraggingHorizontalScrollbar = false;
            e.Pointer.Capture(null);
            return;
        }

        if (_isDraggingSelection)
        {
            _isDraggingSelection = false;
            e.Pointer.Capture(null);
            if (_selectionAnchor == _caretOffset)
            {
                _selectionAnchor = -1;
            }
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_document is null)
        {
            return;
        }

        if (_completionItems.Count > 0 && _completionPopupRect.Contains(e.GetPosition(this)))
        {
            const int maxVisible = 8;
            var maxScroll = Math.Max(0, _completionItems.Count - maxVisible);
            var delta = e.Delta.Y > 0 ? -3 : 3;
            _completionScrollOffset = Math.Clamp(_completionScrollOffset + delta, 0, maxScroll);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            _horizontalOffset -= e.Delta.Y * _charWidth * 6;
            ClampScrollOffsets();
        }
        else
        {
            _verticalOffset -= e.Delta.Y * _lineHeight * 3;
            _horizontalOffset -= e.Delta.X * _charWidth * 6;
            ClampScrollOffsets();
        }

        EmitViewportChanged();
        InvalidateVisual();
        e.Handled = true;
    }

    private static readonly HashSet<string> HtmlVoidElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input",
        "link", "meta", "param", "source", "track", "wbr"
    };

    private static bool IsMarkupLanguage(TextDocument document)
    {
        var lang = document.LanguageId;
        if (string.Equals(lang, "html", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(lang, "razor", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(lang, "xml", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(lang, "xaml", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(lang, "xhtml", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var ext = Path.GetExtension(document.FilePath);
        return ext.Equals(".html", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".htm", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".xhtml", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".razor", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".cshtml", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".xml", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".xaml", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".axaml", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool TryGetSelfCloseMatchLength(TextDocument document, int caretOffset, out int replaceLength)
    {
        replaceLength = 0;
        if (!TryGetAutoCloseTagName(document, caretOffset, out var openTagName))
        {
            return false;
        }

        var expectedClose = $"></{openTagName}>";
        if (caretOffset + expectedClose.Length > document.Length)
        {
            return false;
        }

        var after = document.GetText(caretOffset, expectedClose.Length);
        if (!string.Equals(after, expectedClose, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        replaceLength = expectedClose.Length;
        return true;
    }

    internal static bool TryGetAutoCloseTagName(TextDocument document, int caretOffset, out string tagName)
    {
        tagName = string.Empty;
        if (caretOffset <= 0)
        {
            return false;
        }

        if (IsRazorDocument(document) && IsInsideRazorCodeBlock(document.GetText(), caretOffset))
        {
            return false;
        }

        var lookbackStart = Math.Max(0, caretOffset - 512);
        var slice = document.GetText(lookbackStart, caretOffset - lookbackStart);

        // Ignore self-closing `<Foo /`
        var trimmedEnd = slice.TrimEnd();
        if (trimmedEnd.EndsWith('/'))
        {
            return false;
        }

        var lt = -1;
        for (var i = slice.Length - 1; i >= 0; i--)
        {
            if (slice[i] == '>')
            {
                return false;
            }

            if (slice[i] == '<')
            {
                lt = i;
                break;
            }
        }

        if (lt < 0 || lt + 1 >= slice.Length)
        {
            return false;
        }

        var first = slice[lt + 1];
        if (first is '/' or '!' or '?')
        {
            return false;
        }

        var nameEnd = lt + 1;
        while (nameEnd < slice.Length && (char.IsLetterOrDigit(slice[nameEnd]) || slice[nameEnd] is '-' or '_' or ':' or '.'))
        {
            nameEnd++;
        }

        if (nameEnd == lt + 1)
        {
            return false;
        }

        var candidate = slice.Substring(lt + 1, nameEnd - (lt + 1));
        if (HtmlVoidElements.Contains(candidate))
        {
            return false;
        }

        tagName = candidate;
        return true;
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (_document is null || string.IsNullOrEmpty(e.Text))
        {
            return;
        }

        // Ignorujeme kontrolní znaky (Enter/Tab/Backspace řeší OnKeyDown).
        if (e.Text.Length == 1 && char.IsControl(e.Text[0]))
        {
            return;
        }

        if (e.Text.Length == 1)
        {
            var ch = e.Text[0];
            var closePair = ch switch
            {
                '(' => ')',
                '[' => ']',
                '{' => '}',
                '"' => '"',
                '\'' => '\'',
                _ => '\0'
            };

            // Přeskočení uzavírací závorky/uvozovky, pokud už stojí hned za kurzorem.
            if (!TryGetSelectionRange(out _, out _) &&
                ch is ')' or ']' or '}' or '"' or '\'' &&
                _caretOffset < _document.Length &&
                _document.GetText(_caretOffset, 1)[0] == ch)
            {
                _caretOffset++;
                ResetCaretBlink();
                EnsureCaretVisible();
                EmitCaretPosition();
                InvalidateVisual();
                e.Handled = true;
                return;
            }

            // Pokud uživatel napíše `/` před `></tagName>` pro stejný tag, změní jej na self-closing `/>`.
            if (ch == '/' &&
                !TryGetSelectionRange(out _, out _) &&
                IsMarkupLanguage(_document) &&
                TryGetSelfCloseMatchLength(_document, _caretOffset, out var closeSuffixLength))
            {
                _document.Replace(_caretOffset, closeSuffixLength, "/>");
                _caretOffset += 2;
                _selectionAnchor = -1;
                ResetCaretBlink();
                EnsureCaretVisible();
                EmitCaretPosition();
                InvalidateVisual();
                e.Handled = true;
                return;
            }

            // Automatické uzavírání HTML / Razor / XML tagů při napsání `>`.
            if (ch == '>' &&
                !TryGetSelectionRange(out _, out _) &&
                IsMarkupLanguage(_document) &&
                TryGetAutoCloseTagName(_document, _caretOffset, out var tagToClose))
            {
                var insert = $"></{tagToClose}>";
                _document.Replace(_caretOffset, 0, insert);
                _caretOffset += 1;
                _selectionAnchor = -1;
                ResetCaretBlink();
                EnsureCaretVisible();
                EmitCaretPosition();
                InvalidateVisual();
                e.Handled = true;
                return;
            }

            // Automatické doplnění párové závorky/uvozovky (nebo obalení výběru).
            if (closePair != '\0')
            {
                if (TryGetSelectionRange(out var selStart, out var selEnd))
                {
                    var selected = _document.GetText(selStart, selEnd - selStart);
                    _document.Replace(selStart, selEnd - selStart, $"{ch}{selected}{closePair}");
                    _selectionAnchor = selStart + 1;
                    _caretOffset = selEnd + 1;
                }
                else
                {
                    _document.Insert(_caretOffset, $"{ch}{closePair}");
                    _caretOffset++;
                }

                ResetCaretBlink();
                EnsureCaretVisible();
                EmitCaretPosition();
                DocumentModified?.Invoke(this, _document);
                InvalidateVisual();

                if (ch == '(')
                {
                    SignatureHelpRequested?.Invoke(this, (_document, _caretOffset));
                }

                e.Handled = true;
                return;
            }
        }

        InsertTextAtCaret(e.Text);

        if (e.Text.Length == 1)
        {
            var ch = e.Text[0];
            if (ch is '(' or ',')
            {
                SignatureHelpRequested?.Invoke(this, (_document, _caretOffset));
            }
            else if (ch == ')')
            {
                HideSignatureHelp();
            }

            if (ch == '.' || char.IsLetter(ch) || ch == '_')
            {
                CompletionRequested?.Invoke(this, (_document, _caretOffset, ch == '.'));
            }
            else if (IsMarkupDocument(_document) && ch is '<' or ':' or '{' or '/' or '"' or '=')
            {
                CompletionRequested?.Invoke(this, (_document, _caretOffset, true));
            }
            else if (char.IsWhiteSpace(ch) || ch is ';' or ',' or ')' or ']' or '}' or '{' or '(')
            {
                HideCompletion();
            }
        }

        e.Handled = true;
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_document is null)
        {
            return;
        }

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

        switch (e.Key)
        {
            case Key.OemMinus when ctrl:
            case Key.Subtract when ctrl:
            case Key.OemQuestion when ctrl && shift:
                HideCompletion();
                NavigateBackRequested?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                break;
            case Key.F12 when ctrl && shift:
                HideCompletion();
                ReferencesRequested?.Invoke(this, (_document, _caretOffset));
                e.Handled = true;
                break;
            case Key.F12 when ctrl:
                HideCompletion();
                ImplementationsRequested?.Invoke(this, (_document, _caretOffset));
                e.Handled = true;
                break;
            case Key.W when ctrl && shift && !alt:
                ShrinkSelectionRequested?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                break;
            case Key.W when ctrl && !alt:
                ExpandSelectionRequested?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                break;
            case Key.Enter when alt:
            case Key.OemPeriod when ctrl && !alt:
                HideCompletion();
                CodeActionsRequested?.Invoke(this, (_document, _caretOffset));
                e.Handled = true;
                break;
            case Key.Up when alt:
                MoveCurrentLine(-1);
                e.Handled = true;
                break;
            case Key.Down when alt:
                MoveCurrentLine(1);
                e.Handled = true;
                break;
            case Key.OemQuestion when ctrl:
            case Key.Divide when ctrl:
                ToggleLineComment();
                e.Handled = true;
                break;
            case Key.D when ctrl && alt:
                if (TryGetSelectionRange(out var occStart, out var occEnd))
                {
                    var needle = _document.GetText(occStart, occEnd - occStart);
                    var next = _multiCursor.FindNextOccurrence(_document.GetText(), needle, occEnd);
                    if (next is { } n)
                    {
                        _multiCursor.AddCaret(n + needle.Length);
                        InvalidateVisual();
                    }
                }

                e.Handled = true;
                break;
            case Key.D when ctrl:
                DuplicateCurrentLine();
                e.Handled = true;
                break;
            case Key.Space when ctrl && shift:
                SignatureHelpRequested?.Invoke(this, (_document, _caretOffset));
                e.Handled = true;
                break;
            case Key.Space when ctrl:
                CompletionRequested?.Invoke(this, (_document, _caretOffset, true));
                e.Handled = true;
                break;
            case Key.Left:
                HideCompletion();
                MoveCaretHorizontal(-1, shift);
                if (_signatureHelp is not null)
                {
                    SignatureHelpRequested?.Invoke(this, (_document, _caretOffset));
                }

                e.Handled = true;
                break;
            case Key.Right:
                HideCompletion();
                MoveCaretHorizontal(1, shift);
                if (_signatureHelp is not null)
                {
                    SignatureHelpRequested?.Invoke(this, (_document, _caretOffset));
                }

                e.Handled = true;
                break;
            case Key.Up:
                if (_codeActions.Count > 0)
                {
                    _selectedCodeActionIndex = Math.Max(0, _selectedCodeActionIndex - 1);
                    InvalidateVisual();
                }
                else if (_completionItems.Count > 0)
                {
                    _selectedCompletionIndex = Math.Max(0, _selectedCompletionIndex - 1);
                    if (_selectedCompletionIndex < _completionScrollOffset)
                    {
                        _completionScrollOffset = _selectedCompletionIndex;
                    }

                    InvalidateVisual();
                }
                else if (_signatureHelp is { Overloads.Count: > 1 })
                {
                    var count = _signatureHelp.Overloads.Count;
                    _activeSignatureOverloadIndex = (_activeSignatureOverloadIndex - 1 + count) % count;
                    InvalidateVisual();
                }
                else
                {
                    MoveCaretVertical(-1, shift);
                }

                e.Handled = true;
                break;
            case Key.Down:
                if (_codeActions.Count > 0)
                {
                    _selectedCodeActionIndex = Math.Min(_codeActions.Count - 1, _selectedCodeActionIndex + 1);
                    InvalidateVisual();
                }
                else if (_completionItems.Count > 0)
                {
                    const int maxVisible = 8;
                    _selectedCompletionIndex = Math.Min(_completionItems.Count - 1, _selectedCompletionIndex + 1);
                    if (_selectedCompletionIndex >= _completionScrollOffset + maxVisible)
                    {
                        _completionScrollOffset = _selectedCompletionIndex - maxVisible + 1;
                    }

                    InvalidateVisual();
                }
                else if (_signatureHelp is { Overloads.Count: > 1 })
                {
                    var count = _signatureHelp.Overloads.Count;
                    _activeSignatureOverloadIndex = (_activeSignatureOverloadIndex + 1) % count;
                    InvalidateVisual();
                }
                else
                {
                    MoveCaretVertical(1, shift);
                }

                e.Handled = true;
                break;
            case Key.Home:
                HideCompletion();
                if (ctrl)
                {
                    MoveCaretTo(0, shift);
                }
                else
                {
                    var (line, _) = _document.GetPosition(_caretOffset);
                    MoveCaretTo(_document.GetLineStartOffset(line), shift);
                }

                if (_signatureHelp is not null)
                {
                    SignatureHelpRequested?.Invoke(this, (_document, _caretOffset));
                }

                e.Handled = true;
                break;
            case Key.End:
                HideCompletion();
                if (ctrl)
                {
                    MoveCaretTo(_document.Length, shift);
                }
                else
                {
                    var (line, _) = _document.GetPosition(_caretOffset);
                    MoveCaretTo(_document.GetLineStartOffset(line) + _document.GetLineLength(line), shift);
                }

                if (_signatureHelp is not null)
                {
                    SignatureHelpRequested?.Invoke(this, (_document, _caretOffset));
                }

                e.Handled = true;
                break;
            case Key.PageUp:
                if (_completionItems.Count > 0)
                {
                    const int maxVisible = 8;
                    _selectedCompletionIndex = Math.Max(0, _selectedCompletionIndex - maxVisible);
                    _completionScrollOffset = Math.Min(_completionScrollOffset, _selectedCompletionIndex);
                    InvalidateVisual();
                }
                else
                {
                    MoveCaretVertical(-Math.Max(1, VisibleLineCount - 1), shift);
                }

                e.Handled = true;
                break;
            case Key.PageDown:
                if (_completionItems.Count > 0)
                {
                    const int maxVisible = 8;
                    var maxScroll = Math.Max(0, _completionItems.Count - maxVisible);
                    _selectedCompletionIndex = Math.Min(_completionItems.Count - 1, _selectedCompletionIndex + maxVisible);
                    if (_selectedCompletionIndex >= _completionScrollOffset + maxVisible)
                    {
                        _completionScrollOffset = Math.Min(maxScroll, _selectedCompletionIndex - maxVisible + 1);
                    }

                    InvalidateVisual();
                }
                else
                {
                    MoveCaretVertical(Math.Max(1, VisibleLineCount - 1), shift);
                }

                e.Handled = true;
                break;
            case Key.Enter:
                if (_codeActions.Count > 0)
                {
                    ApplySelectedCodeAction();
                }
                else if (_completionItems.Count > 0)
                {
                    CommitSelectedCompletion();
                }
                else
                {
                    HandleSmartEnter();
                    if (_signatureHelp is not null)
                    {
                        SignatureHelpRequested?.Invoke(this, (_document, _caretOffset));
                    }
                }

                e.Handled = true;
                break;
            case Key.Tab:
                if (_completionItems.Count > 0)
                {
                    CommitSelectedCompletion();
                }
                else if (shift || TryGetSelectionRange(out var tabSelStart, out var tabSelEnd) && _document.GetLineFromOffset(tabSelStart) != _document.GetLineFromOffset(tabSelEnd))
                {
                    IndentSelection(unindent: shift);
                }
                else if (!shift && _activeTabStops.Count > 0 && _activeTabStopIndex + 1 < _activeTabStops.Count)
                {
                    _activeTabStopIndex++;
                    var stop = _activeTabStops[_activeTabStopIndex];
                    SelectRange(Math.Clamp(stop.Start, 0, _document.Length), Math.Clamp(stop.Length, 0, _document.Length - Math.Clamp(stop.Start, 0, _document.Length)));
                    if (_activeTabStopIndex == _activeTabStops.Count - 1)
                    {
                        _activeTabStops.Clear();
                        _activeTabStopIndex = -1;
                    }
                }
                else if (!shift && !TryGetSelectionRange(out _, out _) && SnippetExpander is not null &&
                         SnippetExpander(_document, _caretOffset) is { } snippet)
                {
                    var start = Math.Clamp(snippet.ReplaceStart, 0, _document.Length);
                    var len = Math.Clamp(snippet.ReplaceLength, 0, _document.Length - start);
                    _document.Replace(start, len, snippet.NewText);
                    _activeTabStops.Clear();
                    _activeTabStopIndex = -1;
                    if (snippet.TabStops is { Count: > 0 })
                    {
                        _activeTabStops.AddRange(snippet.TabStops.Select(ts => (start + ts.OffsetInReplacement, ts.Length)));
                        _activeTabStopIndex = 0;
                        var first = _activeTabStops[0];
                        SelectRange(Math.Clamp(first.Start, 0, _document.Length), Math.Clamp(first.Length, 0, _document.Length - Math.Clamp(first.Start, 0, _document.Length)));
                    }
                    else
                    {
                        _caretOffset = Math.Clamp(start + snippet.CaretOffsetInReplacement, 0, _document.Length);
                        _selectionAnchor = -1;
                    }

                    ResetCaretBlink();
                    EnsureCaretVisible();
                    EmitCaretPosition();
                    DocumentModified?.Invoke(this, _document);
                    InvalidateVisual();
                }
                else
                {
                    InsertTextAtCaret(_insertSpaces ? new string(' ', SpacesPerTab) : "\t");
                }

                e.Handled = true;
                break;
            case Key.Back:
                HandleBackspace();
                if (_completionItems.Count > 0)
                {
                    CompletionRequested?.Invoke(this, (_document, _caretOffset, false));
                }

                if (_signatureHelp is not null)
                {
                    SignatureHelpRequested?.Invoke(this, (_document, _caretOffset));
                }

                e.Handled = true;
                break;
            case Key.Delete:
                HandleDelete();
                HideCompletion();
                if (_signatureHelp is not null)
                {
                    SignatureHelpRequested?.Invoke(this, (_document, _caretOffset));
                }

                e.Handled = true;
                break;
            case Key.Escape:
                if (_multiCursor.HasExtraCarets)
                {
                    _multiCursor.Clear();
                    InvalidateVisual();
                    e.Handled = true;
                }

                if (_codeActions.Count > 0)
                {
                    HideCodeActions();
                    e.Handled = true;
                }

                if (_completionItems.Count > 0)
                {
                    HideCompletion();
                    e.Handled = true;
                }

                if (_signatureHelp is not null)
                {
                    HideSignatureHelp();
                    e.Handled = true;
                }

                HideHoverTip();
                break;
            case Key.A when ctrl:
                _selectionAnchor = 0;
                _caretOffset = _document.Length;
                EmitCaretPosition();
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Z when ctrl && shift:
            case Key.Y when ctrl:
                if (_document.Redo(out var redoCaret))
                {
                    _caretOffset = Math.Clamp(redoCaret, 0, _document.Length);
                    _selectionAnchor = -1;
                    DocumentModified?.Invoke(this, _document);
                    EnsureCaretVisible();
                    EmitCaretPosition();
                    InvalidateVisual();
                }

                e.Handled = true;
                break;
            case Key.Z when ctrl:
                if (_document.Undo(out var undoCaret))
                {
                    _caretOffset = Math.Clamp(undoCaret, 0, _document.Length);
                    _selectionAnchor = -1;
                    DocumentModified?.Invoke(this, _document);
                    EnsureCaretVisible();
                    EmitCaretPosition();
                    InvalidateVisual();
                }

                e.Handled = true;
                break;
            case Key.S when ctrl:
                SaveRequested?.Invoke(this, _document);
                e.Handled = true;
                break;
            case Key.C when ctrl && !alt:
                e.Handled = true;
                await CopySelectionAsync();
                break;
            case Key.X when ctrl && !alt:
                e.Handled = true;
                await CutSelectionAsync();
                break;
            case Key.V when ctrl && !alt:
                e.Handled = true;
                await PasteAsync();
                break;
        }
    }

    private void InsertTextAtCaret(string text)
    {
        if (_document is null)
        {
            return;
        }

        if (_multiCursor.HasExtraCarets)
        {
            _caretOffset = _multiCursor.InsertAtAllCarets(_document, _caretOffset, text);
            _selectionAnchor = -1;
            DocumentModified?.Invoke(this, _document);
            ResetCaretBlink();
            EnsureCaretVisible();
            EmitCaretPosition();
            InvalidateVisual();
            return;
        }

        if (TryGetSelectionRange(out var selStart, out var selEnd))
        {
            _document.Replace(selStart, selEnd - selStart, text);
            _caretOffset = selStart + text.Length;
            _selectionAnchor = -1;
        }
        else
        {
            _document.Insert(_caretOffset, text);
            _caretOffset += text.Length;
        }

        DocumentModified?.Invoke(this, _document);
        ResetCaretBlink();
        EnsureCaretVisible();
        EmitCaretPosition();
        InvalidateVisual();
    }

    private void HandleSmartEnter()
    {
        if (_document is null)
        {
            return;
        }

        DeleteSelection();
        var (line, col) = _document.GetPosition(_caretOffset);
        var lineText = _document.GetLine(line);
        var indentEnd = 0;
        while (indentEnd < lineText.Length && lineText[indentEnd] is ' ' or '\t')
        {
            indentEnd++;
        }

        var baseIndent = lineText[..indentEnd];
        var beforeCaret = col > 0 ? lineText[..Math.Min(col, lineText.Length)].TrimEnd() : string.Empty;
        var afterCaret = col < lineText.Length ? lineText[col..].TrimStart() : string.Empty;
        var nl = _document.LineEnding;
        var extraIndent = _insertSpaces ? new string(' ', SpacesPerTab) : "\t";

        if (beforeCaret.EndsWith('{') && afterCaret.StartsWith('}'))
        {
            var insert = $"{nl}{baseIndent}{extraIndent}{nl}{baseIndent}";
            _document.Insert(_caretOffset, insert);
            _caretOffset += nl.Length + baseIndent.Length + extraIndent.Length;
        }
        else if (beforeCaret.EndsWith('{'))
        {
            var insert = $"{nl}{baseIndent}{extraIndent}";
            _document.Insert(_caretOffset, insert);
            _caretOffset += insert.Length;
        }
        else
        {
            var insert = $"{nl}{baseIndent}";
            _document.Insert(_caretOffset, insert);
            _caretOffset += insert.Length;
        }

        _selectionAnchor = -1;
        ResetCaretBlink();
        EnsureCaretVisible();
        EmitCaretPosition();
        DocumentModified?.Invoke(this, _document);
        InvalidateVisual();
    }

    private void IndentSelection(bool unindent)
    {
        if (_document is null)
        {
            return;
        }

        var hasSel = TryGetSelectionRange(out var selStart, out var selEnd);
        var firstLine = _document.GetLineFromOffset(hasSel ? selStart : _caretOffset);
        var lastLine = _document.GetLineFromOffset(hasSel ? Math.Max(selStart, selEnd - 1) : _caretOffset);
        var indent = _insertSpaces ? new string(' ', SpacesPerTab) : "\t";
        var totalDelta = 0;

        for (var line = lastLine; line >= firstLine; line--)
        {
            var lineStart = _document.GetLineStartOffset(line);
            var lineText = _document.GetLine(line);
            if (unindent)
            {
                var remove = 0;
                if (lineText.StartsWith('\t'))
                {
                    remove = 1;
                }
                else
                {
                    while (remove < SpacesPerTab && remove < lineText.Length && lineText[remove] == ' ')
                    {
                        remove++;
                    }
                }

                if (remove > 0)
                {
                    _document.Delete(lineStart, remove);
                    totalDelta -= remove;
                }
            }
            else
            {
                _document.Insert(lineStart, indent);
                totalDelta += indent.Length;
            }
        }

        if (hasSel)
        {
            _selectionAnchor = _document.GetLineStartOffset(firstLine);
            _caretOffset = Math.Clamp(selEnd + totalDelta, 0, _document.Length);
        }
        else
        {
            _caretOffset = Math.Clamp(_caretOffset + totalDelta, 0, _document.Length);
        }

        ResetCaretBlink();
        EnsureCaretVisible();
        EmitCaretPosition();
        DocumentModified?.Invoke(this, _document);
        InvalidateVisual();
    }

    private void ToggleLineComment()
    {
        if (_document is null)
        {
            return;
        }

        var hasSel = TryGetSelectionRange(out var selStart, out var selEnd);
        var firstLine = _document.GetLineFromOffset(hasSel ? selStart : _caretOffset);
        var lastLine = _document.GetLineFromOffset(hasSel ? Math.Max(selStart, selEnd - 1) : _caretOffset);

        var allCommented = true;
        for (var line = firstLine; line <= lastLine; line++)
        {
            var trimmed = _document.GetLine(line).TrimStart();
            if (trimmed.Length > 0 && !trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                allCommented = false;
                break;
            }
        }

        var totalDelta = 0;
        for (var line = lastLine; line >= firstLine; line--)
        {
            var lineStart = _document.GetLineStartOffset(line);
            var lineText = _document.GetLine(line);
            var indentLen = 0;
            while (indentLen < lineText.Length && lineText[indentLen] is ' ' or '\t')
            {
                indentLen++;
            }

            if (allCommented)
            {
                if (indentLen + 1 < lineText.Length && lineText[indentLen] == '/' && lineText[indentLen + 1] == '/')
                {
                    var removeLen = indentLen + 2 < lineText.Length && lineText[indentLen + 2] == ' ' ? 3 : 2;
                    _document.Delete(lineStart + indentLen, removeLen);
                    totalDelta -= removeLen;
                }
            }
            else if (lineText.Trim().Length > 0)
            {
                _document.Insert(lineStart + indentLen, "// ");
                totalDelta += 3;
            }
        }

        _caretOffset = Math.Clamp(_caretOffset + totalDelta, 0, _document.Length);
        ResetCaretBlink();
        EnsureCaretVisible();
        EmitCaretPosition();
        DocumentModified?.Invoke(this, _document);
        InvalidateVisual();
    }

    private void DuplicateCurrentLine()
    {
        if (_document is null)
        {
            return;
        }

        var (line, col) = _document.GetPosition(_caretOffset);
        var lineStart = _document.GetLineStartOffset(line);
        var lineText = _document.GetLine(line);
        var insertAt = lineStart + lineText.Length;
        var insertText = $"{_document.LineEnding}{lineText}";
        _document.Insert(insertAt, insertText);
        _caretOffset = insertAt + _document.LineEnding.Length + col;
        _selectionAnchor = -1;
        ResetCaretBlink();
        EnsureCaretVisible();
        EmitCaretPosition();
        DocumentModified?.Invoke(this, _document);
        InvalidateVisual();
    }

    private void MoveCurrentLine(int direction)
    {
        if (_document is null)
        {
            return;
        }

        var (line, col) = _document.GetPosition(_caretOffset);
        var targetLine = line + direction;
        if (targetLine < 0 || targetLine >= _document.LineCount)
        {
            return;
        }

        var currentText = _document.GetLine(line);
        var targetText = _document.GetLine(targetLine);
        var nl = _document.LineEnding;

        var firstLine = Math.Min(line, targetLine);
        var firstStart = _document.GetLineStartOffset(firstLine);
        var secondEnd = _document.GetLineStartOffset(firstLine + 1) + _document.GetLineLength(firstLine + 1);
        var replacement = direction < 0
            ? $"{currentText}{nl}{targetText}"
            : $"{targetText}{nl}{currentText}";

        _document.Replace(firstStart, secondEnd - firstStart, replacement);
        _caretOffset = _document.GetLineStartOffset(targetLine) + Math.Min(col, currentText.Length);
        _selectionAnchor = -1;
        ResetCaretBlink();
        EnsureCaretVisible();
        EmitCaretPosition();
        DocumentModified?.Invoke(this, _document);
        InvalidateVisual();
    }

    private void HandleBackspace()
    {
        if (_document is null)
        {
            return;
        }

        if (_multiCursor.HasExtraCarets)
        {
            _caretOffset = _multiCursor.BackspaceAtAllCarets(_document, _caretOffset);
            _selectionAnchor = -1;
            DocumentModified?.Invoke(this, _document);
            ResetCaretBlink();
            EnsureCaretVisible();
            EmitCaretPosition();
            InvalidateVisual();
            return;
        }

        if (DeleteSelection())
        {
            return;
        }

        if (_caretOffset <= 0)
        {
            return;
        }

        var deleteLen = 1;
        var deleteStart = _caretOffset - 1;

        // Smazání prázdného páru závorek/uvozovek `()`, `[]`, `{}`, `""`, `''`.
        if (_caretOffset < _document.Length)
        {
            var prevCh = _document.GetText(_caretOffset - 1, 1)[0];
            var nextCh = _document.GetText(_caretOffset, 1)[0];
            if ((prevCh == '(' && nextCh == ')') ||
                (prevCh == '[' && nextCh == ']') ||
                (prevCh == '{' && nextCh == '}') ||
                (prevCh == '"' && nextCh == '"') ||
                (prevCh == '\'' && nextCh == '\''))
            {
                deleteStart = _caretOffset - 1;
                deleteLen = 2;
            }
        }

        // Správné smazání CRLF jako jednoho konce řádku.
        if (deleteLen == 1 && deleteStart > 0 && _document.GetText(deleteStart, 1) == "\n" && _document.GetText(deleteStart - 1, 1) == "\r")
        {
            deleteStart--;
            deleteLen = 2;
        }

        _document.Delete(deleteStart, deleteLen);
        _caretOffset = deleteStart;
        DocumentModified?.Invoke(this, _document);
        ResetCaretBlink();
        EnsureCaretVisible();
        EmitCaretPosition();
        InvalidateVisual();
    }

    private void HandleDelete()
    {
        if (_document is null)
        {
            return;
        }

        if (_multiCursor.HasExtraCarets)
        {
            _caretOffset = _multiCursor.DeleteAtAllCarets(_document, _caretOffset);
            _selectionAnchor = -1;
            DocumentModified?.Invoke(this, _document);
            ResetCaretBlink();
            EnsureCaretVisible();
            EmitCaretPosition();
            InvalidateVisual();
            return;
        }

        if (DeleteSelection())
        {
            return;
        }

        if (_caretOffset >= _document.Length)
        {
            return;
        }

        var deleteLen = 1;
        if (_caretOffset + 1 < _document.Length && _document.GetText(_caretOffset, 2) == "\r\n")
        {
            deleteLen = 2;
        }

        _document.Delete(_caretOffset, deleteLen);
        DocumentModified?.Invoke(this, _document);
        ResetCaretBlink();
        EnsureCaretVisible();
        EmitCaretPosition();
        InvalidateVisual();
    }

    private bool DeleteSelection()
    {
        if (_document is null || !TryGetSelectionRange(out var selStart, out var selEnd))
        {
            return false;
        }

        _document.Delete(selStart, selEnd - selStart);
        _caretOffset = selStart;
        _selectionAnchor = -1;
        DocumentModified?.Invoke(this, _document);
        ResetCaretBlink();
        EnsureCaretVisible();
        EmitCaretPosition();
        InvalidateVisual();
        return true;
    }

    private void MoveCaretHorizontal(int delta, bool extendSelection)
    {
        if (_document is null)
        {
            return;
        }

        if (!extendSelection && TryGetSelectionRange(out var selStart, out var selEnd))
        {
            MoveCaretTo(delta < 0 ? selStart : selEnd, extendSelection: false);
            return;
        }

        var target = _caretOffset;
        if (delta < 0)
        {
            target = Math.Max(0, target - 1);
            if (target > 0 && _document.GetText(target - 1, 2) == "\r\n")
            {
                target--;
            }
        }
        else if (delta > 0)
        {
            target = Math.Min(_document.Length, target + 1);
            if (target < _document.Length && target > 0 && _document.GetText(target - 1, 2) == "\r\n")
            {
                target++;
            }
        }

        MoveCaretTo(target, extendSelection);
    }

    private void MoveCaretVertical(int deltaLines, bool extendSelection)
    {
        if (_document is null)
        {
            return;
        }

        var (line, col) = _document.GetPosition(_caretOffset);
        var targetLine = Math.Clamp(line + deltaLines, 0, Math.Max(0, _document.LineCount - 1));
        var targetOffset = _document.GetOffset(targetLine, col);
        MoveCaretTo(targetOffset, extendSelection);
    }

    private void MoveCaretTo(int offset, bool extendSelection)
    {
        if (_document is null)
        {
            return;
        }

        if (extendSelection)
        {
            if (_selectionAnchor < 0)
            {
                _selectionAnchor = _caretOffset;
            }
        }
        else
        {
            _selectionAnchor = -1;
        }

        _caretOffset = Math.Clamp(offset, 0, _document.Length);
        ResetCaretBlink();
        EnsureCaretVisible();
        EmitCaretPosition();
        InvalidateVisual();
    }

    private int HitTestOffset(Point point)
    {
        if (_document is null)
        {
            return 0;
        }

        var lineIndex = GetLineIndexFromDocumentY(point.Y + _verticalOffset);
        var lineStartOffset = _document.GetLineStartOffset(lineIndex);
        var lineText = _document.GetLine(lineIndex);
        var relativeX = point.X - GetTextOriginX() + _horizontalOffset;
        var column = FindColumnAtX(lineText, lineStartOffset, relativeX);
        return _document.GetOffset(lineIndex, column);
    }

    private void SelectWordAt(int offset)
    {
        if (_document is null)
        {
            return;
        }

        var (line, col) = _document.GetPosition(offset);
        var lineText = _document.GetLine(line);
        if (lineText.Length == 0)
        {
            return;
        }

        var start = Math.Clamp(col, 0, lineText.Length - 1);
        var end = start;
        var isWord = IsWordChar(lineText[start]);

        while (start > 0 && IsWordChar(lineText[start - 1]) == isWord)
        {
            start--;
        }

        while (end < lineText.Length && IsWordChar(lineText[end]) == isWord)
        {
            end++;
        }

        var lineStart = _document.GetLineStartOffset(line);
        _selectionAnchor = lineStart + start;
        _caretOffset = lineStart + end;
        EmitCaretPosition();
        InvalidateVisual();
    }

    private static bool IsWordChar(char ch) => char.IsLetterOrDigit(ch) || ch == '_';

    private bool TryGetSelectionRange(out int start, out int end)
    {
        if (_selectionAnchor < 0 || _selectionAnchor == _caretOffset)
        {
            start = 0;
            end = 0;
            return false;
        }

        start = Math.Min(_selectionAnchor, _caretOffset);
        end = Math.Max(_selectionAnchor, _caretOffset);
        return true;
    }

    public async Task CopySelectionAsync()
    {
        if (_document is null || !TryGetSelectionRange(out var selStart, out var selEnd))
        {
            return;
        }

        var selectedText = _document.GetText(selStart, selEnd - selStart);
        await WriteToClipboardAsync(selectedText);
    }

    public async Task CutSelectionAsync()
    {
        if (_document is null || !TryGetSelectionRange(out var selStart, out var selEnd))
        {
            return;
        }

        var selectedText = _document.GetText(selStart, selEnd - selStart);
        DeleteSelection();
        await WriteToClipboardAsync(selectedText);
    }

    private async Task WriteToClipboardAsync(string text)
    {
        _internalClipboardText = text;
        _preferInternalClipboard = false;
        _systemClipboardSnapshot = null;

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            _preferInternalClipboard = true;
            return;
        }

        try
        {
            await clipboard.SetTextAsync(text);
            var readBack = await TryReadSystemClipboardAsync(clipboard);
            if (!string.Equals(readBack, text, StringComparison.Ordinal))
            {
                _systemClipboardSnapshot = readBack;
                _preferInternalClipboard = true;
            }
        }
        catch
        {
            _preferInternalClipboard = true;
        }
    }

    public async Task PasteAsync()
    {
        string? sysText = null;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            sysText = await TryReadSystemClipboardAsync(clipboard);
        }

        string? textToInsert;
        if (_preferInternalClipboard &&
            string.Equals(sysText, _systemClipboardSnapshot, StringComparison.Ordinal))
        {
            textToInsert = _internalClipboardText;
        }
        else if (!string.IsNullOrEmpty(sysText))
        {
            _preferInternalClipboard = false;
            textToInsert = sysText;
        }
        else
        {
            textToInsert = _internalClipboardText;
        }

        if (!string.IsNullOrEmpty(textToInsert))
        {
            InsertTextAtCaret(textToInsert);
        }
    }

    private static async Task<string?> TryReadSystemClipboardAsync(global::Avalonia.Input.Platform.IClipboard clipboard)
    {
        try
        {
            var getTask = clipboard.GetTextAsync();
            var completed = await Task.WhenAny(getTask, Task.Delay(500));
            return completed == getTask ? await getTask : null;
        }
        catch
        {
            return null;
        }
    }

    private void EnsureCaretVisible()
    {
        if (_document is null || Bounds.Height <= 0)
        {
            return;
        }

        var (line, col) = _document.GetPosition(_caretOffset);
        var caretY = GetLineTopY(line);
        if (caretY < _verticalOffset)
        {
            _verticalOffset = caretY;
        }
        else if (caretY + _lineHeight > _verticalOffset + Bounds.Height)
        {
            _verticalOffset = caretY + _lineHeight - Bounds.Height;
        }

        var textAreaWidth = Math.Max(40, Bounds.Width - GetTextOriginX() - 16);
        var caretX = MeasureColumnX(_document.GetLine(line), _document.GetLineStartOffset(line), col);
        if (caretX < _horizontalOffset)
        {
            _horizontalOffset = caretX;
        }
        else if (caretX + _charWidth > _horizontalOffset + textAreaWidth)
        {
            _horizontalOffset = caretX + _charWidth - textAreaWidth;
        }

        ClampScrollOffsets();
        EmitViewportChanged();
    }

    private void ResetCaretBlink()
    {
        _caretVisible = true;
        if (IsFocused)
        {
            _caretBlinkTimer.Stop();
            _caretBlinkTimer.Start();
        }
    }

    private void EmitLineMarkers()
    {
        var markers = new Dictionary<int, DiagnosticSeverity>();
        if (_document is not null && _diagnostics.Count > 0)
        {
            foreach (var diag in _diagnostics)
            {
                var line = _document.GetLineFromOffset(diag.Start);
                if (!markers.TryGetValue(line, out var existing) || diag.Severity > existing)
                {
                    markers[line] = diag.Severity;
                }
            }
        }

        LineMarkersChanged?.Invoke(this, markers);
    }

    private void EmitCaretPosition()
    {
        if (_document is null)
        {
            return;
        }

        var (line, col) = _document.GetPosition(_caretOffset);
        CaretPositionChanged?.Invoke(this, (line + 1, col + 1));
    }

    private void EmitViewportChanged() => ViewportChanged?.Invoke(this, EventArgs.Empty);

    private void OnDocumentContentChanged(object? sender, TextDocumentChangedEventArgs e)
    {
        if (_document is not null)
        {
            var maxOffset = _document.Length;
            if (_caretOffset > maxOffset)
            {
                _caretOffset = maxOffset;
            }
            if (_selectionAnchor > maxOffset)
            {
                _selectionAnchor = maxOffset;
            }
        }

        EmitViewportChanged();
        InvalidateVisual();
    }

    private void OnThemeChanged(object? sender, ThemeDefinition e) =>
        Dispatcher.UIThread.Post(InvalidateThemeCache);

    private void DrawWhitespaceForLine(DrawingContext context, string lineText, int lineStartOffset, double drawX, double y)
    {
        var brush = _gutterForegroundBrush!;
        var cy = y + _lineHeight * 0.5;
        var dashPen = new Pen(brush, 1.0, lineCap: PenLineCap.Round);

        for (var i = 0; i < lineText.Length; i++)
        {
            var ch = lineText[i];
            if (ch == ' ')
            {
                var x1 = drawX + MeasureColumnX(lineText, lineStartOffset, i);
                var x2 = drawX + MeasureColumnX(lineText, lineStartOffset, i + 1);
                var cx = (x1 + x2) * 0.5;
                context.DrawEllipse(brush, null, new Point(cx, cy), 1.1, 1.1);
            }
            else if (ch == '\t')
            {
                var x1 = drawX + MeasureColumnX(lineText, lineStartOffset, i);
                var x2 = drawX + MeasureColumnX(lineText, lineStartOffset, i + 1);
                var pad = Math.Min(3.0, Math.Max(0.5, (x2 - x1) * 0.15));
                if (x2 - pad > x1 + pad)
                {
                    context.DrawLine(dashPen, new Point(x1 + pad, cy), new Point(x2 - pad, cy));
                }
            }
            else
            {
                break;
            }
        }
    }

    private void OnEditorFontChanged(object? sender, EditorFontSettings font) =>
        Dispatcher.UIThread.Post(() => ApplyFont(font.FontFamily, font.FontSize));

    private void OnShowWhitespaceChanged(object? sender, bool showWhitespace) =>
        Dispatcher.UIThread.Post(() =>
        {
            _showWhitespace = showWhitespace;
            InvalidateVisual();
        });

    private void OnInsertSpacesChanged(object? sender, bool insertSpaces) =>
        Dispatcher.UIThread.Post(() => _insertSpaces = insertSpaces);

    private void OnWordWrapChanged(object? sender, bool wordWrap) =>
        Dispatcher.UIThread.Post(() =>
        {
            _wordWrap = wordWrap;
            ClampScrollOffsets();
            InvalidateVisual();
        });

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        ClampScrollOffsets();
        EmitViewportChanged();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnThemeChanged;
            _themeService.ThemeChanged += OnThemeChanged;
        }

        if (_uiSettings is not null)
        {
            _uiSettings.EditorFontChanged -= OnEditorFontChanged;
            _uiSettings.EditorFontChanged += OnEditorFontChanged;
            _uiSettings.ShowWhitespaceChanged -= OnShowWhitespaceChanged;
            _uiSettings.ShowWhitespaceChanged += OnShowWhitespaceChanged;
            _uiSettings.InsertSpacesChanged -= OnInsertSpacesChanged;
            _uiSettings.InsertSpacesChanged += OnInsertSpacesChanged;
            _uiSettings.WordWrapChanged -= OnWordWrapChanged;
            _uiSettings.WordWrapChanged += OnWordWrapChanged;
            _showWhitespace = _uiSettings.ShowWhitespace;
            _insertSpaces = _uiSettings.InsertSpaces;
            _wordWrap = _uiSettings.WordWrap;
            ApplyFont(_uiSettings.EditorFontFamily, _uiSettings.EditorFontSize);
        }

        if (_document is not null)
        {
            _document.ContentChanged -= OnDocumentContentChanged;
            _document.ContentChanged += OnDocumentContentChanged;
        }

        InvalidateThemeCache();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _caretBlinkTimer.Stop();
        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnThemeChanged;
        }

        if (_uiSettings is not null)
        {
            _uiSettings.EditorFontChanged -= OnEditorFontChanged;
            _uiSettings.ShowWhitespaceChanged -= OnShowWhitespaceChanged;
            _uiSettings.InsertSpacesChanged -= OnInsertSpacesChanged;
            _uiSettings.WordWrapChanged -= OnWordWrapChanged;
        }

        if (_document is not null)
        {
            _document.ContentChanged -= OnDocumentContentChanged;
        }
    }
}
