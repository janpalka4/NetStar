using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public class CSharpNavigationTests
{
    [Fact]
    public async Task DocumentSymbolProvider_ExtractsTypesAndMembers()
    {
        var source = """
            namespace Demo;

            public interface IGreeter
            {
                string Greet(string name);
            }

            public sealed class Greeter : IGreeter
            {
                public string Prefix { get; set; } = "Hello";

                public Greeter() { }

                public string Greet(string name) => $"{Prefix}, {name}";
            }
            """;

        var doc = new TextDocument(source, "Greeter.cs", "csharp");
        var provider = new CSharpDocumentSymbolProvider();
        var symbols = await provider.GetSymbolsAsync(doc, CancellationToken.None);

        Assert.Equal(2, symbols.Count);

        var iface = Assert.Single(symbols, s => s.Name == "IGreeter");
        Assert.Equal(DocumentSymbolKind.Interface, iface.Kind);
        Assert.Contains(iface.Children!, m => m.Name == "Greet(string)" && m.Kind == DocumentSymbolKind.Method);

        var cls = Assert.Single(symbols, s => s.Name == "Greeter");
        Assert.Equal(DocumentSymbolKind.Class, cls.Kind);
        Assert.Contains(cls.Children!, m => m.Name == "Prefix" && m.Kind == DocumentSymbolKind.Property);
        Assert.Contains(cls.Children!, m => m.Name == "Greeter()" && m.Kind == DocumentSymbolKind.Constructor);
        Assert.Contains(cls.Children!, m => m.Name == "Greet(string)" && m.Kind == DocumentSymbolKind.Method);
    }

    [Fact]
    public async Task DefinitionProvider_ResolvesTypeAcrossFiles()
    {
        using var workspace = new CSharpWorkspaceService();
        var defSource = """
            namespace Demo;

            public class TargetService
            {
                public void Run() { }
            }
            """;
        var useSource = """
            namespace Demo;

            public class Caller
            {
                public void Go(TargetService service)
                {
                    service.Run();
                }
            }
            """;

        workspace.SyncFileFromDisk("/tmp/TargetService.cs", defSource);
        var callerDoc = new TextDocument(useSource, "/tmp/Caller.cs", "csharp");
        var provider = new CSharpDefinitionProvider(workspace);

        var typePos = useSource.IndexOf("TargetService", StringComparison.Ordinal) + 2;
        var typeDef = await provider.GetDefinitionAsync(callerDoc, typePos, CancellationToken.None);

        Assert.NotNull(typeDef);
        Assert.Equal("/tmp/TargetService.cs", typeDef!.FilePath);
        Assert.Equal("TargetService", typeDef.SymbolName);
        Assert.Equal(3, typeDef.Line);

        var runPos = useSource.IndexOf("Run()", StringComparison.Ordinal) + 1;
        var runDef = await provider.GetDefinitionAsync(callerDoc, runPos, CancellationToken.None);

        Assert.NotNull(runDef);
        Assert.Equal("/tmp/TargetService.cs", runDef!.FilePath);
        Assert.Equal("Run", runDef.SymbolName);
        Assert.Equal(5, runDef.Line);
    }

    [Fact]
    public async Task ImplementationProvider_FindsInterfaceMethodAndTypeImplementations()
    {
        using var workspace = new CSharpWorkspaceService();
        var ifaceSource = """
            namespace Demo;

            public interface INotifier
            {
                void Send(string message);
            }
            """;
        var emailSource = """
            namespace Demo;

            public sealed class EmailNotifier : INotifier
            {
                public void Send(string message) { }
            }
            """;
        var smsSource = """
            namespace Demo;

            public sealed class SmsNotifier : INotifier
            {
                public void Send(string message) { }
            }
            """;

        workspace.SyncFileFromDisk("/tmp/EmailNotifier.cs", emailSource);
        workspace.SyncFileFromDisk("/tmp/SmsNotifier.cs", smsSource);

        var ifaceDoc = new TextDocument(ifaceSource, "/tmp/INotifier.cs", "csharp");
        var provider = new CSharpImplementationProvider(workspace);

        // Method implementations
        var methodPos = ifaceSource.IndexOf("Send", StringComparison.Ordinal) + 1;
        var methodImpls = await provider.GetImplementationsAsync(ifaceDoc, methodPos, CancellationToken.None);
        Assert.Equal(2, methodImpls.Count);
        Assert.Contains(methodImpls, l => l.SymbolName == "EmailNotifier.Send" && l.Line == 5);
        Assert.Contains(methodImpls, l => l.SymbolName == "SmsNotifier.Send" && l.Line == 5);

        // Interface type implementations
        var typePos = ifaceSource.IndexOf("INotifier", StringComparison.Ordinal) + 2;
        var typeImpls = await provider.GetImplementationsAsync(ifaceDoc, typePos, CancellationToken.None);
        Assert.Equal(2, typeImpls.Count);
        Assert.Contains(typeImpls, l => l.SymbolName == "EmailNotifier");
        Assert.Contains(typeImpls, l => l.SymbolName == "SmsNotifier");
    }

    [Fact]
    public async Task ReferencesProvider_FindsUsagesAcrossFiles()
    {
        using var workspace = new CSharpWorkspaceService();
        var defSource = """
            namespace Demo;

            public sealed class Calculator
            {
                public int Add(int a, int b) => a + b;
            }
            """;
        var callerSource = """
            namespace Demo;

            public sealed class App
            {
                public int Compute()
                {
                    var calc = new Calculator();
                    return calc.Add(1, 2) + calc.Add(3, 4);
                }
            }
            """;

        workspace.SyncFileFromDisk("/tmp/App.cs", callerSource);
        var defDoc = new TextDocument(defSource, "/tmp/Calculator.cs", "csharp");
        var provider = new CSharpReferencesProvider(workspace);

        var methodPos = defSource.IndexOf("Add", StringComparison.Ordinal) + 1;
        var usages = await provider.FindReferencesAsync(defDoc, methodPos, CancellationToken.None);

        Assert.Equal(2, usages.Count);
        Assert.All(usages, u => Assert.Equal("/tmp/App.cs", u.FilePath));
        Assert.All(usages, u => Assert.Equal(8, u.Line));
    }
}
