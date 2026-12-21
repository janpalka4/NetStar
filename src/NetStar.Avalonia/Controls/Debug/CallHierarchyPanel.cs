using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Debug;

/// <summary>
/// Displays static incoming and outgoing call hierarchy powered by <see cref="ICallHierarchyProvider"/>.
/// </summary>
public sealed class CallHierarchyPanel : UserControl
{
    private readonly TextBlock _headerText = new() { Classes = { "muted" }, FontSize = 11.5, Margin = new Thickness(8, 6) };
    private readonly TreeView _tree = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0) };

    public event EventHandler<(string FilePath, int Line, int Column)>? NavigateRequested;

    public CallHierarchyPanel()
    {
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(_headerText, 0);
        Grid.SetRow(_tree, 1);
        root.Children.Add(_headerText);
        root.Children.Add(_tree);
        Content = root;

        _headerText.Text = "Place caret on a method and invoke Call Hierarchy (Ctrl+K, Ctrl+T).";
    }

    public async Task ShowAsync(ICallHierarchyProvider provider, CallHierarchyItem rootItem, CancellationToken cancellationToken = default)
    {
        _tree.Items.Clear();
        _headerText.Text = $"{rootItem.DisplayName}  ({Path.GetFileName(rootItem.FilePath)}:{rootItem.Line})";

        var incomingRoot = new TreeViewItem
        {
            Header = new TextBlock { Text = "Incoming Calls", FontSize = 12, FontWeight = FontWeight.SemiBold },
            IsExpanded = true
        };
        var outgoingRoot = new TreeViewItem
        {
            Header = new TextBlock { Text = "Outgoing Calls", FontSize = 12, FontWeight = FontWeight.SemiBold },
            IsExpanded = true
        };

        _tree.Items.Add(incomingRoot);
        _tree.Items.Add(outgoingRoot);

        var incoming = await provider.GetIncomingCallsAsync(rootItem, cancellationToken);
        foreach (var call in incoming)
        {
            incomingRoot.Items.Add(CreateCallNode(provider, call, isIncoming: true));
        }

        var outgoing = await provider.GetOutgoingCallsAsync(rootItem, cancellationToken);
        foreach (var call in outgoing)
        {
            outgoingRoot.Items.Add(CreateCallNode(provider, call, isIncoming: false));
        }

        if (incoming.Count == 0)
        {
            incomingRoot.Items.Add(new TreeViewItem { Header = new TextBlock { Text = "(none)", Classes = { "muted" }, FontSize = 11 } });
        }

        if (outgoing.Count == 0)
        {
            outgoingRoot.Items.Add(new TreeViewItem { Header = new TextBlock { Text = "(none)", Classes = { "muted" }, FontSize = 11 } });
        }
    }

    private TreeViewItem CreateCallNode(ICallHierarchyProvider provider, CallHierarchyCall call, bool isIncoming)
    {
        var loc = call.CallSites.FirstOrDefault();
        var file = !string.IsNullOrWhiteSpace(loc.FilePath) ? loc.FilePath : call.Item.FilePath;
        var line = loc.Line > 0 ? loc.Line : call.Item.Line;
        var col = loc.Column > 0 ? loc.Column : call.Item.Column;

        var label = new TextBlock
        {
            Text = $"{call.Item.DisplayName}  [{Path.GetFileName(file)}:{line}]",
            FontSize = 11.5
        };

        var node = new TreeViewItem { Header = label };
        node.DoubleTapped += (_, e) =>
        {
            NavigateRequested?.Invoke(this, (file, line, col));
            e.Handled = true;
        };

        var loaded = false;
        node.Items.Add(new TreeViewItem { Header = new TextBlock { Text = "Loading...", Classes = { "muted" }, FontSize = 11 } });
        node.PropertyChanged += async (_, e) =>
        {
            if (e.Property == TreeViewItem.IsExpandedProperty && node.IsExpanded && !loaded)
            {
                loaded = true;
                node.Items.Clear();
                var children = isIncoming
                    ? await provider.GetIncomingCallsAsync(call.Item)
                    : await provider.GetOutgoingCallsAsync(call.Item);
                foreach (var child in children)
                {
                    node.Items.Add(CreateCallNode(provider, child, isIncoming));
                }

                if (children.Count == 0)
                {
                    node.Items.Add(new TreeViewItem { Header = new TextBlock { Text = "(none)", Classes = { "muted" }, FontSize = 11 } });
                }
            }
        };

        return node;
    }
}
