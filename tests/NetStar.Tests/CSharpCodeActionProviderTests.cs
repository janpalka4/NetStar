using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using Xunit;

namespace NetStar.Tests;

public sealed class CSharpCodeActionProviderTests
{
    [Fact]
    public async Task GetCodeActionsAsync_UnresolvedStringBuilder_SuggestsUsingSystemText()
    {
        const string code = """
            public class Demo
            {
                public void Run()
                {
                    StringBuilder sb = new();
                }
            }
            """;

        var position = code.IndexOf("StringBuilder", StringComparison.Ordinal) + 3;
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument(code, "Demo.cs");

        var actions = await provider.GetCodeActionsAsync(doc, position, CancellationToken.None);

        var usingAction = Assert.Single(actions, a => a.Title == "using System.Text;");
        var edit = Assert.Single(usingAction.Edits);
        Assert.Equal(0, edit.Start);
        Assert.Contains("using System.Text;", edit.NewText);
    }

    [Fact]
    public async Task GetCodeActionsAsync_AlreadyImportedType_ReturnsEmpty()
    {
        const string code = """
            using System.Text;

            public class Demo
            {
                public void Run()
                {
                    StringBuilder sb = new();
                }
            }
            """;

        var position = code.IndexOf("StringBuilder", StringComparison.Ordinal) + 3;
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument(code, "Demo.cs");

        var actions = await provider.GetCodeActionsAsync(doc, position, CancellationToken.None);

        Assert.Empty(actions);
    }

    [Fact]
    public async Task GetCodeActionsAsync_InsertsAfterExistingUsings()
    {
        const string code = """
            using System;

            public class Demo
            {
                public void Run()
                {
                    StringBuilder sb = new();
                }
            }
            """;

        var position = code.IndexOf("StringBuilder", StringComparison.Ordinal) + 2;
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument(code, "Demo.cs");

        var actions = await provider.GetCodeActionsAsync(doc, position, CancellationToken.None);

        var usingAction = Assert.Single(actions, a => a.Title == "using System.Text;");
        var edit = Assert.Single(usingAction.Edits);
        Assert.Equal("using System;".Length, edit.Start);
    }

    [Fact]
    public async Task CompletionProvider_UnimportedType_SetsRequiredNamespace()
    {
        const string code = """
            public class Demo
            {
                public void Run()
                {
                    StringB
                }
            }
            """;

        var position = code.IndexOf("StringB", StringComparison.Ordinal) + "StringB".Length;
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCompletionProvider(workspace);
        var doc = new TextDocument(code, "Demo.cs");

        var items = await provider.GetCompletionsAsync(doc, position, CancellationToken.None);

        Assert.Contains(items, i => i.Label == "StringBuilder" && i.RequiredNamespace == "System.Text");
    }

    [Fact]
    public async Task GetCodeActionsAsync_HonorsCancellationToken()
    {
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument("StringBuilder sb;", "Demo.cs");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.GetCodeActionsAsync(doc, 3, cts.Token));
    }

    [Fact]
    public async Task GetCodeActionsAsync_ConvertVarToExplicitType()
    {
        const string code = """
            public class Demo
            {
                public void Run()
                {
                    var items = new List<int>();
                }
            }
            """;

        var position = code.IndexOf("var", StringComparison.Ordinal) + 1;
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument(code, "Demo.cs");

        var actions = await provider.GetCodeActionsAsync(doc, position, CancellationToken.None);

        var action = Assert.Single(actions, a => a.Title == "Use explicit type 'List<int>'");
        var edit = Assert.Single(action.Edits);
        Assert.Equal("var".Length, edit.Length);
        Assert.Equal("List<int>", edit.NewText);
    }

    [Fact]
    public async Task GetCodeActionsAsync_AddBracesToIfStatement()
    {
        const string code = """
            public class Demo
            {
                public void Run(bool flag)
                {
                    if (flag)
                        return;
                }
            }
            """;

        var position = code.IndexOf("if (", StringComparison.Ordinal) + 1;
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument(code, "Demo.cs");

        var actions = await provider.GetCodeActionsAsync(doc, position, CancellationToken.None);

        var action = Assert.Single(actions, a => a.Title == "Add braces to 'if'");
        var edit = Assert.Single(action.Edits);
        var updated = code.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.NewText);
        Assert.Contains("if (flag)\n        {\n            return;\n        }", updated.Replace("\r\n", "\n"));
    }

    [Fact]
    public async Task GetCodeActionsAsync_ChopAndWrapArgumentList()
    {
        const string singleLine = """
            public class Demo
            {
                public void Run()
                {
                    Call(1, 2, 3);
                }
                void Call(int a, int b, int c) {}
            }
            """;

        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCodeActionProvider(workspace);
        var singleDoc = new TextDocument(singleLine, "Demo.cs");
        var pos = singleLine.IndexOf("1, 2", StringComparison.Ordinal);

        var chopActions = await provider.GetCodeActionsAsync(singleDoc, pos, CancellationToken.None);
        var chop = Assert.Single(chopActions, a => a.Title == "Chop line (multi-line)");
        var chopped = singleLine.Remove(chop.Edits[0].Start, chop.Edits[0].Length).Insert(chop.Edits[0].Start, chop.Edits[0].NewText);
        Assert.Contains("(\n            1,\n            2,\n            3\n        )", chopped.Replace("\r\n", "\n"));

        var multiDoc = new TextDocument(chopped, "Demo.cs");
        var multiPos = chopped.IndexOf("1,", StringComparison.Ordinal);
        var wrapActions = await provider.GetCodeActionsAsync(multiDoc, multiPos, CancellationToken.None);
        var wrap = Assert.Single(wrapActions, a => a.Title == "Wrap line (single-line)");
        var wrapped = chopped.Remove(wrap.Edits[0].Start, wrap.Edits[0].Length).Insert(wrap.Edits[0].Start, wrap.Edits[0].NewText);
        Assert.Contains("Call(1, 2, 3);", wrapped);
    }

    [Fact]
    public async Task GetCodeActionsAsync_UnimplementedInterface_GeneratesNotImplementedExceptionStubs()
    {
        const string code = """
            public interface IService
            {
                void DoWork(int count);
                string GetName();
                int Value { get; set; }
            }

            public class ServiceImpl : IService
            {
            }
            """;

        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument(code, "ServiceImpl.cs");
        var pos = code.IndexOf("IService", code.IndexOf("class ServiceImpl", StringComparison.Ordinal), StringComparison.Ordinal) + 2;

        var actions = await provider.GetCodeActionsAsync(doc, pos, CancellationToken.None);

        var action = Assert.Single(actions, a => a.Title == "Implement interface 'IService'");
        var updated = CSharpNamespaceHelper.ApplyEdits(code, action.Edits);

        Assert.Contains("public void DoWork(int count)", updated);
        Assert.Contains("public string GetName()", updated);
        Assert.Contains("public int Value", updated);
        Assert.Contains("throw new NotImplementedException();", updated);
        Assert.Contains("get => throw new NotImplementedException();", updated);
        Assert.Contains("set => throw new NotImplementedException();", updated);
    }

    [Fact]
    public async Task GetCodeActionsAsync_PartiallyImplementedInterface_GeneratesOnlyMissingMembers()
    {
        const string code = """
            public interface IRunner
            {
                void Start();
                void Stop();
            }

            public class MyRunner : IRunner
            {
                public void Start()
                {
                }
            }
            """;

        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument(code, "MyRunner.cs");
        var pos = code.IndexOf("MyRunner", StringComparison.Ordinal) + 2;

        var actions = await provider.GetCodeActionsAsync(doc, pos, CancellationToken.None);

        var action = Assert.Single(actions, a => a.Title == "Implement interface 'IRunner'");
        var updated = CSharpNamespaceHelper.ApplyEdits(code, action.Edits);

        Assert.Contains("public void Stop()", updated);
        Assert.Contains("throw new NotImplementedException();", updated);
        // Should not duplicate the already implemented Start method.
        Assert.Equal(1, updated.Split("public void Start()").Length - 1);
    }

    [Fact]
    public async Task GetCodeActionsAsync_SingleLineClassUnimplementedInterface_ExpandsBraces()
    {
        const string code = """
            public interface IGreeter
            {
                string Greet(string name);
            }

            public class Greeter : IGreeter { }
            """;

        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument(code, "Greeter.cs");
        var pos = code.IndexOf("IGreeter", code.IndexOf("class Greeter", StringComparison.Ordinal), StringComparison.Ordinal) + 2;

        var actions = await provider.GetCodeActionsAsync(doc, pos, CancellationToken.None);

        var action = Assert.Single(actions, a => a.Title == "Implement interface 'IGreeter'");
        var updated = CSharpNamespaceHelper.ApplyEdits(code, action.Edits);

        Assert.Contains("public string Greet(string name)", updated);
        Assert.Contains("throw new NotImplementedException();", updated);
    }
}
