using NetStar.Plugin.CSharp.Debug;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class BlazorDebugHelperTests
{
    [Fact]
    public void SelectServerAssembly_ExcludesFrameworkWwwrootAndRefCopies()
    {
        var candidates = new[]
        {
            "/app/bin/Debug/net11.0/wwwroot/_framework/MyBlazorApp.dll",
            "/app/bin/Debug/net11.0/ref/MyBlazorApp.dll",
            "/app/bin/Debug/net11.0/refint/MyBlazorApp.dll",
            "/app/bin/Debug/net11.0/nested/MyBlazorApp.dll",
            "/app/bin/Debug/net11.0/MyBlazorApp.dll"
        };

        var selected = BlazorDebugHelper.SelectServerAssembly(candidates, "MyBlazorApp");

        Assert.Equal("/app/bin/Debug/net11.0/MyBlazorApp.dll", selected);
    }

    [Fact]
    public void ExtractListeningUrl_ParsesKestrelStartupMessage()
    {
        Assert.Equal(
            "https://localhost:7123",
            BlazorDebugHelper.ExtractListeningUrl("info: Microsoft.Hosting.Lifetime[14] Now listening on: https://localhost:7123"));
        Assert.Equal(
            "http://localhost:5000",
            BlazorDebugHelper.ExtractListeningUrl("Now listening on: http://localhost:5000"));
        Assert.Null(BlazorDebugHelper.ExtractListeningUrl("Application started. Press Ctrl+C to shut down."));
    }

    [Fact]
    public void ResolveBrowserUrl_CombinesListeningUrlAndLaunchUrl()
    {
        var profile = new LaunchProfile
        {
            Id = "https",
            Name = "https",
            ApplicationUrls = ["http://localhost:5000", "https://localhost:7001"],
            LaunchBrowser = true,
            LaunchUrl = "counter"
        };

        Assert.Equal("https://localhost:7001/counter", BlazorDebugHelper.ResolveBrowserUrl(profile));
        Assert.Equal("http://localhost:5123/counter", BlazorDebugHelper.ResolveBrowserUrl(profile, "http://localhost:5123"));
    }

    [Fact]
    public void BuildLaunchEnvironment_DefaultsDevelopmentForBlazorWebProject()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"netstar-blazor-dbg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var csproj = Path.Combine(tempDir, "WebApp.csproj");
            File.WriteAllText(csproj, "<Project Sdk=\"Microsoft.NET.Sdk.Web\"></Project>");

            var profile = new LaunchProfile
            {
                Id = "http",
                Name = "http",
                ProjectPath = csproj,
                ApplicationUrls = ["http://localhost:5200"]
            };

            var env = BlazorDebugHelper.BuildLaunchEnvironment(profile, tempDir);

            Assert.Equal("http://localhost:5200", env["ASPNETCORE_URLS"]);
            Assert.Equal("Development", env["ASPNETCORE_ENVIRONMENT"]);
            Assert.Equal("Development", env["DOTNET_ENVIRONMENT"]);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
