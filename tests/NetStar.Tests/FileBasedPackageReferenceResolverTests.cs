using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class FileBasedPackageReferenceResolverTests
{
    [Fact]
    public void ParsePackageDirectives_ParsesVersionsWildcardsAndDeduplicates()
    {
        const string source = """
            #:sdk Microsoft.NET.Sdk
            #:package MimeKit@4.15.0
            #:package Newtonsoft.Json
            #:package WildCard.Pkg@*
            #:package mimekit@4.15.1
            #:package
            #:property PublishAot=false
            #:project ../Shared/Shared.csproj

            var s = "#:package NotADirective@1.0.0";
            """;

        var result = FileBasedPackageReferenceResolver.ParsePackageDirectives(source);

        Assert.Equal(3, result.Count);
        Assert.Contains(result, d => d.Id.Equals("MimeKit", StringComparison.OrdinalIgnoreCase) && d.Version == "4.15.1");
        Assert.Contains(result, d => d.Id == "Newtonsoft.Json" && d.Version is null);
        Assert.Contains(result, d => d.Id == "WildCard.Pkg" && d.Version is null);
        Assert.DoesNotContain(result, d => d.Id == "NotADirective");
    }

    [Fact]
    public void ResolveReferenceAssemblies_PrefersRefAndBestCompatibleTfm()
    {
        var tempCache = CreateTempDir();
        try
        {
            var pkgDir = Path.Combine(tempCache, "samplepkg", "1.2.3");
            var libNet8 = Path.Combine(pkgDir, "lib", "net8.0");
            var libNet48 = Path.Combine(pkgDir, "lib", "net48");
            var refNet10 = Path.Combine(pkgDir, "ref", "net10.0");
            Directory.CreateDirectory(libNet8);
            Directory.CreateDirectory(libNet48);
            Directory.CreateDirectory(refNet10);

            File.WriteAllBytes(Path.Combine(libNet8, "SamplePkg.dll"), []);
            File.WriteAllBytes(Path.Combine(libNet48, "SamplePkg.dll"), []);
            var expectedDll = Path.Combine(refNet10, "SamplePkg.dll");
            File.WriteAllBytes(expectedDll, []);

            var resolved = FileBasedPackageReferenceResolver.ResolveReferenceAssemblies(
                "#:package SamplePkg@1.2.3\n",
                tempCache);

            var single = Assert.Single(resolved);
            Assert.Equal(expectedDll, single);
        }
        finally
        {
            DeleteTempDir(tempCache);
        }
    }

    [Fact]
    public void ResolveReferenceAssemblies_ResolvesTransitiveNuspecDependencies()
    {
        var tempCache = CreateTempDir();
        try
        {
            var rootPkg = Path.Combine(tempCache, "rootpkg", "1.0.0");
            var rootLib = Path.Combine(rootPkg, "lib", "net10.0");
            Directory.CreateDirectory(rootLib);
            File.WriteAllBytes(Path.Combine(rootLib, "RootPkg.dll"), []);
            File.WriteAllText(
                Path.Combine(rootPkg, "rootpkg.nuspec"),
                """
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata>
                    <id>RootPkg</id>
                    <version>1.0.0</version>
                    <dependencies>
                      <group targetFramework=".NETStandard2.1">
                        <dependency id="LeafPkg" version="[2.0.0, )" />
                      </group>
                    </dependencies>
                  </metadata>
                </package>
                """);

            // Install 2.1.0 to verify minimum-range fallback for transitive dependency.
            var leafLib = Path.Combine(tempCache, "leafpkg", "2.1.0", "lib", "netstandard2.1");
            Directory.CreateDirectory(leafLib);
            File.WriteAllBytes(Path.Combine(leafLib, "LeafPkg.dll"), []);

            var resolved = FileBasedPackageReferenceResolver.ResolveReferenceAssemblies(
                "#:package RootPkg@1.0.0\n",
                tempCache);

            Assert.Equal(2, resolved.Count);
            Assert.Contains(resolved, p => p.EndsWith("RootPkg.dll", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(resolved, p => p.EndsWith("LeafPkg.dll", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            DeleteTempDir(tempCache);
        }
    }

    [Fact]
    public void ResolveReferenceAssemblies_ReturnsEmptyForMissingPackage()
    {
        var tempCache = CreateTempDir();
        try
        {
            var resolved = FileBasedPackageReferenceResolver.ResolveReferenceAssemblies(
                "#:package Does.Not.Exist@9.9.9\n",
                tempCache);

            Assert.Empty(resolved);
        }
        finally
        {
            DeleteTempDir(tempCache);
        }
    }

    [Fact]
    public async Task DiagnosticProvider_ResolvesTypesFromFileBasedPackageAndUpdatesOnEdit()
    {
        var tempCache = CreateTempDir();
        var scriptDir = CreateTempDir();
        try
        {
            var pkgLib = Path.Combine(tempCache, "fakepkg", "1.0.0", "lib", "net10.0");
            Directory.CreateDirectory(pkgLib);
            CompileHelperAssembly(
                Path.Combine(pkgLib, "FakePkg.dll"),
                "namespace FakePkg; public sealed class FakeGreeter { public string Greet() => \"hi\"; }");

            using var workspace = new CSharpWorkspaceService(tempCache);
            var provider = new CSharpDiagnosticProvider(workspace)
            {
                EnableSemanticDiagnostics = true
            };

            const string withPackage = """
                #:package FakePkg@1.0.0

                using FakePkg;

                var greeter = new FakeGreeter();
                Console.WriteLine(greeter.Greet());
                """;

            var scriptPath = Path.Combine(scriptDir, "app.cs");
            var doc = new NetStar.Core.Editor.TextDocument(withPackage, scriptPath, "csharp");

            var resolvedResult = await provider.GetDiagnosticsAsync(doc, CancellationToken.None);
            Assert.DoesNotContain(resolvedResult.Diagnostics, d => d.Severity == NetStar.Sdk.DiagnosticSeverity.Error);

            // Removing the #:package directive should drop the reference and report CS0246.
            const string withoutPackage = """
                using FakePkg;

                var greeter = new FakeGreeter();
                Console.WriteLine(greeter.Greet());
                """;
            doc.Replace(0, withPackage.Length, withoutPackage);

            var missingResult = await provider.GetDiagnosticsAsync(doc, CancellationToken.None);
            Assert.Contains(missingResult.Diagnostics, d => d.Id == "CS0246" && d.Severity == NetStar.Sdk.DiagnosticSeverity.Error);
        }
        finally
        {
            DeleteTempDir(tempCache);
            DeleteTempDir(scriptDir);
        }
    }

    private static void CompileHelperAssembly(string outputPath, string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var refs = new[]
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location)
        };

        var compilation = CSharpCompilation.Create(
            Path.GetFileNameWithoutExtension(outputPath),
            [tree],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var emitResult = compilation.Emit(outputPath);
        Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));
    }

    private static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), $"netstar-fbp-pkg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTempDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup failures.
        }
    }
}
