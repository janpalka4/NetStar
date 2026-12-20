using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using Xunit;

namespace NetStar.Tests;

public sealed class RazorCodeActionProviderTests
{
    [Fact]
    public async Task GetCodeActionsAsync_SuggestsAtUsingAfterPageDirective()
    {
        const string content = """
            @page "/Error"

            @code {
                private StringBuilder _sb = new();
            }
            """;

        var position = content.IndexOf("StringBuilder", StringComparison.Ordinal) + 3;
        using var workspace = new CSharpWorkspaceService();
        var provider = new RazorCodeActionProvider(new CSharpCodeActionProvider(workspace));
        var doc = new TextDocument(content, "Error.razor", "razor");

        var actions = await provider.GetCodeActionsAsync(doc, position, CancellationToken.None);

        var usingAction = Assert.Single(actions, a => a.Title == "@using System.Text");
        var edit = Assert.Single(usingAction.Edits);
        var updated = content.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.NewText).Replace("\r\n", "\n");
        Assert.StartsWith("@page \"/Error\"\n@using System.Text\n", updated);
    }

    [Fact]
    public async Task GetCodeActionsAsync_ConvertVarToExplicitTypeInsideCodeBlock()
    {
        const string content = """
            @page "/Test"

            @code {
                void Run()
                {
                    var items = new List<int>();
                }
            }
            """;

        var position = content.IndexOf("var items", StringComparison.Ordinal) + 1;
        using var workspace = new CSharpWorkspaceService();
        var provider = new RazorCodeActionProvider(new CSharpCodeActionProvider(workspace));
        var doc = new TextDocument(content, "Test.razor", "razor");

        var actions = await provider.GetCodeActionsAsync(doc, position, CancellationToken.None);

        var action = Assert.Single(actions, a => a.Title == "Use explicit type 'List<int>'");
        var edit = Assert.Single(action.Edits);
        var updated = content.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.NewText);
        Assert.Contains("List<int> items = new List<int>();", updated);
    }

    [Fact]
    public async Task GetCodeActionsAsync_ChopAndWrapMarkupAttributes()
    {
        const string content = """<button class="btn" type="submit" @onclick="Save">Save</button>""";
        var doc = new TextDocument(content, "Btn.razor", "razor");
        using var workspace = new CSharpWorkspaceService();
        var provider = new RazorCodeActionProvider(new CSharpCodeActionProvider(workspace));

        var chopActions = await provider.GetCodeActionsAsync(doc, 10, CancellationToken.None);
        var chop = Assert.Single(chopActions, a => a.Title == "Chop attributes (multi-line)");
        var chopped = content.Remove(chop.Edits[0].Start, chop.Edits[0].Length).Insert(chop.Edits[0].Start, chop.Edits[0].NewText);
        Assert.Contains("<button\n    class=\"btn\"\n    type=\"submit\"\n    @onclick=\"Save\">", chopped.Replace("\r\n", "\n"));

        var multiDoc = new TextDocument(chopped, "Btn.razor", "razor");
        var wrapActions = await provider.GetCodeActionsAsync(multiDoc, 15, CancellationToken.None);
        var wrap = Assert.Single(wrapActions, a => a.Title == "Wrap attributes (single-line)");
        var wrapped = chopped.Remove(wrap.Edits[0].Start, wrap.Edits[0].Length).Insert(wrap.Edits[0].Start, wrap.Edits[0].NewText);
        Assert.Equal(content, wrapped);
    }
}
