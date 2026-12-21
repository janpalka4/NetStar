using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NetStar.Core.Debug;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Debug;

/// <summary>
/// Visual Studio-style compact two-column object inspector table with lazy row expansion
/// and inline memory editing via <see cref="DebugService.SetVariableAsync"/>.
/// Uses a direct <see cref="StackPanel"/> (no nested <see cref="TreeView"/>) so it always
/// measures accurately inside <see cref="DebugDataTipPopup"/> as well as floating windows.
/// </summary>
public sealed class DebugObjectTreeView : UserControl
{
    private readonly StackPanel _rowsPanel = new() { Spacing = 0 };

    private DebugService? _debugService;
    private int _rootVariablesReference;

    public bool IsEditing { get; private set; }

    public DebugObjectTreeView()
    {
        Content = _rowsPanel;
    }

    public void ShowStatus(string message)
    {
        _rowsPanel.Children.Clear();
        _rowsPanel.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 11.5,
            Margin = new Thickness(8, 5),
            TextWrapping = TextWrapping.Wrap,
            Foreground = ResolveBrush("Theme.MutedForeground") ?? Brushes.Gray
        });
    }

    public void Load(DebugService debugService, int variablesReference)
    {
        _debugService = debugService;
        _rootVariablesReference = variablesReference;
        _rowsPanel.Children.Clear();

        if (variablesReference <= 0)
        {
            ShowStatus("(no expandable members)");
            return;
        }

        ShowStatus("Loading...");
        _ = PopulateAsync(_rowsPanel, variablesReference, depth: 0);
    }

    public void Reload()
    {
        if (_debugService is not null && _rootVariablesReference > 0)
        {
            Load(_debugService, _rootVariablesReference);
        }
    }

    private async Task PopulateAsync(StackPanel targetPanel, int parentVariablesReference, int depth)
    {
        if (_debugService is null)
        {
            return;
        }

        try
        {
            var variables = await _debugService.GetVariablesAsync(parentVariablesReference);
            Dispatcher.UIThread.Post(() =>
            {
                targetPanel.Children.Clear();
                foreach (var variable in variables)
                {
                    targetPanel.Children.Add(CreateVariableRow(variable, parentVariablesReference, depth));
                }

                if (variables.Count == 0)
                {
                    targetPanel.Children.Add(new TextBlock
                    {
                        Text = "(empty)",
                        FontSize = 11,
                        Margin = new Thickness(12 + depth * 14, 3, 6, 3),
                        Foreground = ResolveBrush("Theme.MutedForeground") ?? Brushes.Gray
                    });
                }
            });
        }
        catch (Exception ex)
        {
            Dispatcher.UIThread.Post(() =>
            {
                targetPanel.Children.Clear();
                targetPanel.Children.Add(new TextBlock
                {
                    Text = ex.Message,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(8 + depth * 14, 3, 6, 3),
                    Foreground = ResolveBrush("Token.Diagnostic.Error") ?? Brushes.IndianRed
                });
            });
        }
    }

    private Control CreateVariableRow(DebugVariable variable, int parentVariablesReference, int depth)
    {
        var current = variable;
        var container = new StackPanel { Spacing = 0 };

        var hasChildren = variable.VariablesReference > 0;
        var childrenPanel = new StackPanel { Spacing = 0, IsVisible = false };
        var isExpanded = false;
        var isLoaded = false;

        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("190,*"),
            MinHeight = 22
        };

        var rowBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(6, 2, 8, 2),
            Child = rowGrid,
            BorderBrush = ResolveBrush("Theme.Border") ?? Brushes.Transparent,
            Background = Brushes.Transparent
        };

        rowBorder.PointerEntered += (_, _) =>
        {
            if (ResolveBrush("Theme.Accent") is IBrush accent)
            {
                rowBorder.Background = accent;
            }
        };
        rowBorder.PointerExited += (_, _) => rowBorder.Background = Brushes.Transparent;

        // Left column: indent + chevron + icon + member name
        var leftStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            Margin = new Thickness(depth * 14, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        var chevronPath = new global::Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(hasChildren ? "M 4,2.5 L 8.5,6 L 4,9.5 Z" : ""),
            Width = 9,
            Height = 9,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsVisible = hasChildren,
            Fill = ResolveBrush("Theme.MutedForeground") ?? Brushes.Gray,
            Cursor = hasChildren ? new Cursor(StandardCursorType.Hand) : Cursor.Default
        };
        var chevronSlot = new Border
        {
            Width = 12,
            Height = 12,
            Child = chevronPath,
            VerticalAlignment = VerticalAlignment.Center
        };

        leftStack.Children.Add(chevronSlot);
        leftStack.Children.Add(CreateMemberIcon(variable));
        leftStack.Children.Add(new TextBlock
        {
            Text = variable.Name,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = ResolveBrush("Theme.PopoverForeground") ?? Brushes.White
        });

        void ToggleExpand()
        {
            if (!hasChildren)
            {
                return;
            }

            isExpanded = !isExpanded;
            chevronPath.Data = Geometry.Parse(isExpanded ? "M 2,4 L 10,4 L 6,8.5 Z" : "M 4,2.5 L 8.5,6 L 4,9.5 Z");
            chevronPath.Fill = ResolveBrush(isExpanded ? "Theme.PopoverForeground" : "Theme.MutedForeground") ?? Brushes.Gray;
            childrenPanel.IsVisible = isExpanded;
            if (isExpanded && !isLoaded)
            {
                isLoaded = true;
                childrenPanel.Children.Add(new TextBlock
                {
                    Text = "Loading...",
                    FontSize = 11,
                    Margin = new Thickness(24 + depth * 14, 2, 6, 2),
                    Foreground = ResolveBrush("Theme.MutedForeground") ?? Brushes.Gray
                });
                _ = PopulateAsync(childrenPanel, current.VariablesReference, depth + 1);
            }
        }

        if (hasChildren)
        {
            leftStack.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                ToggleExpand();
            };
        }

        // Right column: value (double-click to edit live in memory)
        var valueHost = new ContentControl { VerticalAlignment = VerticalAlignment.Center };
        var valueText = new TextBlock
        {
            Text = variable.Value,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = ResolveBrush("Editor.Foreground") ?? Brushes.LightGray,
            Cursor = new Cursor(StandardCursorType.Ibeam)
        };
        ToolTip.SetTip(valueText, string.IsNullOrWhiteSpace(variable.Type)
            ? "Double-click to edit value in memory"
            : $"{variable.Type}\nDouble-click to edit value in memory");

        valueHost.Content = valueText;
        valueText.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            BeginInlineEdit(valueHost, valueText, parentVariablesReference, current, updated =>
            {
                current = updated;
                valueText.Text = updated.Value;
            });
        };

        Grid.SetColumn(leftStack, 0);
        Grid.SetColumn(valueHost, 1);
        rowGrid.Children.Add(leftStack);
        rowGrid.Children.Add(valueHost);

        container.Children.Add(rowBorder);
        container.Children.Add(childrenPanel);
        return container;
    }

    private void BeginInlineEdit(
        ContentControl host,
        TextBlock displayText,
        int parentVariablesReference,
        DebugVariable variable,
        Action<DebugVariable> onUpdated)
    {
        if (_debugService is null)
        {
            return;
        }

        var editBox = new TextBox
        {
            Text = variable.Value,
            FontSize = 11.5,
            Height = 22,
            MinHeight = 22,
            Padding = new Thickness(4, 1),
            VerticalAlignment = VerticalAlignment.Center
        };

        var finished = false;
        IsEditing = true;
        void Restore()
        {
            if (finished)
            {
                return;
            }

            finished = true;
            IsEditing = false;
            host.Content = displayText;
        }

        editBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Restore();
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                var newValue = editBox.Text ?? string.Empty;
                try
                {
                    var updated = await _debugService.SetVariableAsync(parentVariablesReference, variable.Name, newValue);
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (updated is not null)
                        {
                            onUpdated(updated);
                        }

                        Restore();
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        ToolTip.SetTip(displayText, $"Failed to set value: {ex.Message}");
                        Restore();
                    });
                }
            }
        };

        editBox.LostFocus += (_, _) => Restore();

        host.Content = editBox;
        Dispatcher.UIThread.Post(() =>
        {
            editBox.Focus();
            editBox.SelectAll();
        });
    }

    private static Control CreateMemberIcon(DebugVariable variable)
    {
        var name = variable.Name;
        var val = variable.Value;
        var type = variable.Type ?? string.Empty;

        var isSpecialGroup = name.Contains("Non-Public", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Static", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Results View", StringComparison.OrdinalIgnoreCase);

        var isCollection = val.Contains('[') || type.Contains("[]")
            || type.Contains("List", StringComparison.Ordinal)
            || type.Contains("Dictionary", StringComparison.Ordinal)
            || type.Contains("Collection", StringComparison.Ordinal)
            || type.Contains("Array", StringComparison.Ordinal);

        var isField = !isSpecialGroup && (name.StartsWith('_') || name.StartsWith("m_", StringComparison.Ordinal));

        // 14x14 crisp semantic vector icons drawn in a 16x16 coordinate box
        if (isSpecialGroup)
        {
            return CreateOutlinedCubeIcon("Token.Syntax.Type");
        }

        if (isCollection && variable.VariablesReference > 0)
        {
            // Brackets / array icon: [ ]
            return CreateStrokePathIcon(
                "M 5.5,2.5 H 3 V 13.5 H 5.5 M 10.5,2.5 H 13 V 13.5 H 10.5 M 6.5,6 H 9.5 M 6.5,10 H 9.5",
                "Token.Syntax.Number",
                1.4);
        }

        if (variable.VariablesReference > 0 && !isField)
        {
            return CreateOutlinedCubeIcon("Token.Syntax.Method");
        }

        if (isField)
        {
            // Clean 3D field box (like VS blue field icon)
            return CreateStrokePathIcon(
                "M 2.5,6.2 L 8,3.2 L 13.5,6.2 L 8,9.2 Z M 2.5,6.2 V 10.3 L 8,13.2 L 13.5,10.3 V 6.2 M 8,9.2 V 13.2",
                "Token.Syntax.Property",
                1.25);
        }

        // Crisp property wrench / slider glyph
        return CreateStrokePathIcon(
            "M 11.4,3.1 A 2.6,2.6 0 0 0 8.2,6.4 L 3.1,11.5 A 1.1,1.1 0 0 0 4.6,13 L 9.7,7.9 A 2.6,2.6 0 0 0 13,4.7 L 11.1,6.6 L 9.5,5 Z",
            "Theme.MutedForeground",
            1.2);
    }

    private static Control CreateOutlinedCubeIcon(string colorResourceKey) =>
        CreateStrokePathIcon(
            "M 8,2 L 13.5,5 V 11 L 8,14 L 2.5,11 V 5 Z M 2.5,5 L 8,8 L 13.5,5 M 8,8 V 14",
            colorResourceKey,
            1.3);

    private static Control CreateStrokePathIcon(string pathData, string colorResourceKey, double strokeThickness)
    {
        var brush = ResolveBrush(colorResourceKey) ?? ResolveBrush("Theme.MutedForeground") ?? Brushes.Gray;
        return new Viewbox
        {
            Width = 13,
            Height = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new global::Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(pathData),
                Width = 16,
                Height = 16,
                Stroke = brush,
                StrokeThickness = strokeThickness,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
                Fill = Brushes.Transparent
            }
        };
    }

    private static IBrush? ResolveBrush(string key) =>
        Application.Current?.TryFindResource(key, out var value) == true && value is IBrush brush
            ? brush
            : null;
}
