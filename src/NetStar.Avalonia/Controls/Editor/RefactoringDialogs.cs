using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Editor;

internal sealed record RenameDialogResult(string NewName, bool RenameFile);
internal sealed record CleanupDialogResult(CodeActionScope Scope, CodeCleanupProfile Profile);
internal sealed record FileDiffPreviewItem(string FilePath, string BeforeText, string AfterText);

internal static class RefactoringDialogs
{
    public static async Task<RenameDialogResult?> ShowRenameDialogAsync(
        Window? owner,
        RenameTarget target,
        Func<string, bool> validateIdentifier)
    {
        RenameDialogResult? result = null;
        var dialog = new Window
        {
            Title = $"Rename {target.Kind}",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Application.Current?.FindResource("Theme.Background") as IBrush
        };

        var input = new TextBox
        {
            Classes = { "shadcn" },
            Text = target.SymbolName
        };

        var infoText = new TextBlock
        {
            Text = $"{target.OccurrenceCount} occurrence(s) in {target.FileCount} file(s).",
            FontSize = 11.5,
            Classes = { "muted" }
        };

        var errorText = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Application.Current?.FindResource("Token.Diagnostic.Error") as IBrush,
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap
        };

        var renameFileCheck = new CheckBox
        {
            Content = "Also rename file to match new type name",
            IsChecked = target.SupportsFileRename,
            IsVisible = target.SupportsFileRename,
            FontSize = 12
        };

        var cancelBtn = CreateDialogButton("Cancel", "secondary", 84);
        cancelBtn.Click += (_, _) => dialog.Close();

        var okBtn = CreateDialogButton("Apply", "primary", 84);

        void Submit()
        {
            var newName = input.Text?.Trim() ?? string.Empty;
            if (!validateIdentifier(newName))
            {
                errorText.Text = $"'{newName}' is not a valid C# identifier.";
                errorText.IsVisible = true;
                return;
            }

            result = new RenameDialogResult(newName, target.SupportsFileRename && renameFileCheck.IsChecked == true);
            dialog.Close();
        }

        okBtn.Click += (_, _) => Submit();
        input.TextChanged += (_, _) => errorText.IsVisible = false;
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Submit();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                dialog.Close();
                e.Handled = true;
            }
        };

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = $"Rename '{target.SymbolName}'",
                    FontSize = 13.5,
                    FontWeight = FontWeight.SemiBold
                },
                input,
                infoText,
                renameFileCheck,
                errorText,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Margin = new Thickness(0, 4, 0, 0),
                    Children = { cancelBtn, okBtn }
                }
            }
        };

        dialog.Opened += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };

        if (owner is not null)
        {
            await dialog.ShowDialog(owner);
        }

        return result;
    }

    public static async Task<CleanupDialogResult?> ShowCleanupScopeDialogAsync(
        Window? owner,
        CodeCleanupProfile currentProfile)
    {
        CleanupDialogResult? selected = null;
        var dialog = new Window
        {
            Title = "Code Cleanup (Ctrl+K, Ctrl+E)",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Application.Current?.FindResource("Theme.Background") as IBrush
        };

        var usingsCb = new CheckBox { Content = "Remove & sort usings", IsChecked = currentProfile.RemoveAndSortUsings, FontSize = 12 };
        var nsCb = new CheckBox { Content = "Fix namespaces (NS0001)", IsChecked = currentProfile.FixNamespaces, FontSize = 12 };
        var fileScopedCb = new CheckBox { Content = "Convert to file-scoped namespaces", IsChecked = currentProfile.UseFileScopedNamespaces, FontSize = 12 };
        var varCb = new CheckBox { Content = "Prefer 'var' for local variables", IsChecked = currentProfile.UseVar, FontSize = 12 };
        var formatCb = new CheckBox { Content = "Format document", IsChecked = currentProfile.FormatDocument, FontSize = 12 };

        CodeCleanupProfile ReadProfile() => new(
            RemoveAndSortUsings: usingsCb.IsChecked == true,
            FixNamespaces: nsCb.IsChecked == true,
            UseFileScopedNamespaces: fileScopedCb.IsChecked == true,
            UseVar: varCb.IsChecked == true,
            FormatDocument: formatCb.IsChecked == true);

        var profileCard = CreateCard(new StackPanel
        {
            Spacing = 6,
            Children = { usingsCb, nsCb, fileScopedCb, varCb, formatCb }
        });

        Button CreateScopeButton(string label, string hint, CodeActionScope scope, bool primary = false)
        {
            var btn = new Button
            {
                Classes = { primary ? "primary" : "secondary" },
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = label, FontWeight = FontWeight.Medium, FontSize = 12.5 },
                        new TextBlock { Text = hint, FontSize = 11, Opacity = 0.78 }
                    }
                },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(14, 9)
            };
            btn.Click += (_, _) =>
            {
                selected = new CleanupDialogResult(scope, ReadProfile());
                dialog.Close();
            };
            return btn;
        }

        var cancelBtn = CreateDialogButton("Cancel", "ghost", 80);
        cancelBtn.HorizontalAlignment = HorizontalAlignment.Right;
        cancelBtn.Click += (_, _) => dialog.Close();

        dialog.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                dialog.Close();
                e.Handled = true;
            }
        };

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = "Code Cleanup Profile", FontSize = 13.5, FontWeight = FontWeight.SemiBold },
                profileCard,
                CreateScopeButton("In File", "Clean up the currently active document", CodeActionScope.File, primary: true),
                CreateScopeButton("In Project", "Clean up all C# files in the current project", CodeActionScope.Project),
                CreateScopeButton("In Solution", "Clean up all C# files in the solution", CodeActionScope.Solution),
                cancelBtn
            }
        };

        if (owner is not null)
        {
            await dialog.ShowDialog(owner);
        }

        return selected;
    }

    public static async Task<ChangeSignatureRequest?> ShowChangeSignatureDialogAsync(
        Window? owner,
        SignatureInfo info)
    {
        ChangeSignatureRequest? result = null;
        var items = new ObservableCollection<EditableParam>(
            info.Parameters.Select(p => new EditableParam(p.Name, p.Type, p.OriginalIndex, p.DefaultValue ?? string.Empty)));

        var dialog = new Window
        {
            Title = $"Change Signature — {info.MethodName}",
            Width = 560,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Application.Current?.FindResource("Theme.Background") as IBrush
        };

        var previewText = new TextBlock { FontSize = 12, FontFamily = FontFamily.Parse("JetBrains Mono, monospace"), TextWrapping = TextWrapping.Wrap };
        previewText.Bind(TextBlock.ForegroundProperty, previewText.GetResourceObservable("Token.Syntax.Method"));
        var previewCard = CreateCard(previewText);

        var rowsPanel = new StackPanel { Spacing = 6 };

        void UpdatePreview()
        {
            var ret = string.IsNullOrEmpty(info.ReturnType) ? string.Empty : $"{info.ReturnType} ";
            var ps = string.Join(", ", items.Select(p =>
                string.IsNullOrWhiteSpace(p.DefaultValue) ? $"{p.Type} {p.Name}" : $"{p.Type} {p.Name} = {p.DefaultValue}"));
            previewText.Text = $"{ret}{info.MethodName}({ps})";
        }

        void RebuildRows()
        {
            rowsPanel.Children.Clear();
            for (var i = 0; i < items.Count; i++)
            {
                var idx = i;
                var p = items[i];
                var typeBox = new TextBox { Classes = { "shadcn" }, Text = p.Type, Width = 120 };
                var nameBox = new TextBox { Classes = { "shadcn" }, Text = p.Name, Width = 130 };
                var defBox = new TextBox { Classes = { "shadcn" }, Text = p.DefaultValue, Watermark = "default", Width = 100 };

                typeBox.TextChanged += (_, _) => { p.Type = typeBox.Text ?? string.Empty; UpdatePreview(); };
                nameBox.TextChanged += (_, _) => { p.Name = nameBox.Text ?? string.Empty; UpdatePreview(); };
                defBox.TextChanged += (_, _) => { p.DefaultValue = defBox.Text ?? string.Empty; UpdatePreview(); };

                var upBtn = CreateDialogButton("↑", "ghost", 30);
                upBtn.IsEnabled = idx > 0;
                upBtn.Click += (_, _) => { items.Move(idx, idx - 1); RebuildRows(); UpdatePreview(); };

                var downBtn = CreateDialogButton("↓", "ghost", 30);
                downBtn.IsEnabled = idx < items.Count - 1;
                downBtn.Click += (_, _) => { items.Move(idx, idx + 1); RebuildRows(); UpdatePreview(); };

                var delBtn = CreateDialogButton("×", "ghost", 30);
                delBtn.Click += (_, _) => { items.RemoveAt(idx); RebuildRows(); UpdatePreview(); };

                rowsPanel.Children.Add(new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children = { typeBox, nameBox, defBox, upBtn, downBtn, delBtn }
                });
            }

            UpdatePreview();
        }

        var addBtn = CreateDialogButton("+ Add Parameter", "secondary", 130);
        addBtn.HorizontalAlignment = HorizontalAlignment.Left;
        addBtn.Click += (_, _) =>
        {
            items.Add(new EditableParam($"param{items.Count + 1}", "object", -1, "null"));
            RebuildRows();
        };

        var cancelBtn = CreateDialogButton("Cancel", "secondary", 84);
        cancelBtn.Click += (_, _) => dialog.Close();

        var applyBtn = CreateDialogButton("Apply", "primary", 84);
        applyBtn.Click += (_, _) =>
        {
            var reqParams = items.Select(p => new ParameterSignatureInfo(
                p.Name.Trim(),
                p.Type.Trim(),
                p.OriginalIndex,
                string.IsNullOrWhiteSpace(p.DefaultValue) ? null : p.DefaultValue.Trim())).ToList();
            result = new ChangeSignatureRequest(reqParams);
            dialog.Close();
        };

        RebuildRows();

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = "Change Signature", FontSize = 13.5, FontWeight = FontWeight.SemiBold },
                previewCard,
                rowsPanel,
                addBtn,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { cancelBtn, applyBtn }
                }
            }
        };

        if (owner is not null)
        {
            await dialog.ShowDialog(owner);
        }

        return result;
    }

    public static async Task<bool> ShowSafeDeleteDialogAsync(
        Window? owner,
        SafeDeleteCheckResult check)
    {
        var proceed = false;
        var dialog = new Window
        {
            Title = $"Safe Delete — {check.SymbolName}",
            Width = 480,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Application.Current?.FindResource("Theme.Background") as IBrush
        };

        var statusText = check.CanDeleteSafely
            ? $"No usages of '{check.SymbolName}' were found. Safe to delete."
            : $"Found {check.References.Count} usage(s) of '{check.SymbolName}':";

        var listText = check.CanDeleteSafely
            ? string.Empty
            : string.Join("\n", check.References.Take(10).Select(r => $"• {Path.GetFileName(r.FilePath)}:{r.Line}:{r.Column}"));

        var children = new List<Control>
        {
            new TextBlock { Text = statusText, FontSize = 13, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }
        };

        if (!check.CanDeleteSafely)
        {
            var tb = new TextBlock { Text = listText, FontSize = 12, TextWrapping = TextWrapping.Wrap };
            tb.Bind(TextBlock.ForegroundProperty, tb.GetResourceObservable("Theme.CardForeground"));
            children.Add(CreateCard(tb));
        }

        var cancelBtn = CreateDialogButton("Cancel", "secondary", 84);
        cancelBtn.Click += (_, _) => dialog.Close();

        var deleteBtn = CreateDialogButton(check.CanDeleteSafely ? "Delete" : "Delete Anyway", "destructive", 110);
        deleteBtn.Click += (_, _) => { proceed = true; dialog.Close(); };

        children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { cancelBtn, deleteBtn }
        });

        var rootPanel = new StackPanel { Margin = new Thickness(20), Spacing = 12 };
        foreach (var c in children)
        {
            rootPanel.Children.Add(c);
        }

        dialog.Content = rootPanel;
        if (owner is not null)
        {
            await dialog.ShowDialog(owner);
        }

        return proceed;
    }

    public static async Task<IReadOnlyDictionary<string, string>?> ShowRefactoringDiffPreviewDialogAsync(
        Window? owner,
        string title,
        IReadOnlyList<FileDiffPreviewItem> diffs)
    {
        Dictionary<string, string>? acceptedContents = null;
        var selectedSet = new HashSet<string>(diffs.Select(d => d.FilePath), StringComparer.OrdinalIgnoreCase);
        var hunksByFile = new Dictionary<string, IReadOnlyList<NetStar.Core.Editor.DiffHunk>>(StringComparer.OrdinalIgnoreCase);
        var acceptedHunksByFile = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in diffs)
        {
            var hunks = NetStar.Core.Editor.DiffHunkBuilder.BuildHunks(item.BeforeText, item.AfterText);
            hunksByFile[item.FilePath] = hunks;
            acceptedHunksByFile[item.FilePath] = hunks.Select(h => h.Index).ToHashSet();
        }

        var dialog = new Window
        {
            Title = $"Preview Changes — {title}",
            Width = 780,
            Height = 520,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Application.Current?.FindResource("Theme.Background") as IBrush
        };

        var diffLinesPanel = new StackPanel { Spacing = 1 };

        var diffScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = CreateCard(diffLinesPanel)
        };

        void ShowFileDiff(FileDiffPreviewItem item)
        {
            diffLinesPanel.Children.Clear();
            var hunks = hunksByFile[item.FilePath];
            var acceptedHunks = acceptedHunksByFile[item.FilePath];
            if (hunks.Count == 0)
            {
                var empty = new TextBlock { Text = "(no textual changes)", FontSize = 11.5 };
                empty.Bind(TextBlock.ForegroundProperty, empty.GetResourceObservable("Theme.MutedForeground"));
                diffLinesPanel.Children.Add(empty);
                return;
            }

            foreach (var hunk in hunks)
            {
                var hunkIdx = hunk.Index;
                var hunkHeader = new CheckBox
                {
                    Content = $"Hunk #{hunk.Index + 1} (line {hunk.OldStartLine + 1})",
                    IsChecked = acceptedHunks.Contains(hunkIdx),
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    Margin = new Thickness(0, 6, 0, 2)
                };
                hunkHeader.IsCheckedChanged += (_, _) =>
                {
                    if (hunkHeader.IsChecked == true) acceptedHunks.Add(hunkIdx);
                    else acceptedHunks.Remove(hunkIdx);
                };
                diffLinesPanel.Children.Add(hunkHeader);

                foreach (var rem in hunk.RemovedLines)
                {
                    var tb = new TextBlock
                    {
                        Text = $"- {rem}",
                        FontFamily = FontFamily.Parse("JetBrains Mono, monospace"),
                        FontSize = 11.5,
                        TextWrapping = TextWrapping.NoWrap
                    };
                    tb.Bind(TextBlock.ForegroundProperty, tb.GetResourceObservable("Token.Diagnostic.Error"));
                    diffLinesPanel.Children.Add(tb);
                }

                foreach (var add in hunk.AddedLines)
                {
                    var tb = new TextBlock
                    {
                        Text = $"+ {add}",
                        FontFamily = FontFamily.Parse("JetBrains Mono, monospace"),
                        FontSize = 11.5,
                        TextWrapping = TextWrapping.NoWrap
                    };
                    tb.Bind(TextBlock.ForegroundProperty, tb.GetResourceObservable("Token.Syntax.String"));
                    diffLinesPanel.Children.Add(tb);
                }
            }
        }

        var filesPanel = new StackPanel { Spacing = 4 };
        foreach (var item in diffs)
        {
            var cb = new CheckBox
            {
                Content = Path.GetFileName(item.FilePath),
                IsChecked = true,
                FontSize = 12
            };
            cb.IsCheckedChanged += (_, _) =>
            {
                if (cb.IsChecked == true) selectedSet.Add(item.FilePath);
                else selectedSet.Remove(item.FilePath);
            };
            cb.PointerEntered += (_, _) => ShowFileDiff(item);
            filesPanel.Children.Add(cb);
        }

        if (diffs.Count > 0)
        {
            ShowFileDiff(diffs[0]);
        }

        var bodyGrid = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("230,12,*")
        };
        var filesScroll = new ScrollViewer { Content = CreateCard(filesPanel) };
        Grid.SetColumn(filesScroll, 0);
        Grid.SetColumn(diffScroll, 2);
        bodyGrid.Children.Add(filesScroll);
        bodyGrid.Children.Add(diffScroll);

        var cancelBtn = CreateDialogButton("Cancel", "secondary", 84);
        cancelBtn.Click += (_, _) => dialog.Close();

        var applyBtn = CreateDialogButton($"Apply ({diffs.Count} files)", "primary", 120);
        applyBtn.Click += (_, _) =>
        {
            acceptedContents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in diffs)
            {
                if (!selectedSet.Contains(item.FilePath))
                {
                    continue;
                }

                var hunks = hunksByFile[item.FilePath];
                var acceptedHunks = acceptedHunksByFile[item.FilePath];
                if (acceptedHunks.Count == 0)
                {
                    continue;
                }

                acceptedContents[item.FilePath] = NetStar.Core.Editor.DiffHunkBuilder.ApplyAcceptedHunks(
                    item.BeforeText, hunks, acceptedHunks);
            }

            dialog.Close();
        };

        var root = new Grid
        {
            RowDefinitions = RowDefinitions.Parse("Auto,*,Auto"),
            Margin = new Thickness(20)
        };
        var header = new TextBlock
        {
            Text = $"Review changes for '{title}' ({diffs.Count} files)",
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 12)
        };
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0),
            Children = { cancelBtn, applyBtn }
        };
        Grid.SetRow(header, 0);
        Grid.SetRow(bodyGrid, 1);
        Grid.SetRow(footer, 2);
        root.Children.Add(header);
        root.Children.Add(bodyGrid);
        root.Children.Add(footer);

        dialog.Content = root;
        if (owner is not null)
        {
            await dialog.ShowDialog(owner);
        }

        return acceptedContents;
    }

    private static Button CreateDialogButton(string content, string styleClass, double minWidth) => new()
    {
        Classes = { styleClass },
        Content = content,
        MinWidth = minWidth,
        VerticalContentAlignment = VerticalAlignment.Center,
        HorizontalContentAlignment = HorizontalAlignment.Center
    };

    private static Border CreateCard(Control child)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
            Child = child
        };
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("Theme.Card"));
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("Theme.Border"));
        return card;
    }

    private sealed class EditableParam(string name, string type, int originalIndex, string defaultValue)
    {
        public string Name { get; set; } = name;
        public string Type { get; set; } = type;
        public int OriginalIndex { get; } = originalIndex;
        public string DefaultValue { get; set; } = defaultValue;
    }
}
