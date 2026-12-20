using NetStar.Plugin.CSharp;
using Xunit;

namespace NetStar.Tests;

public sealed class DotNetLaunchProviderTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"netstar-dotnet-launch-{Guid.NewGuid():N}");

    public DotNetLaunchProviderTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void CanHandle_ReturnsTrueForWorkspaceWithCsprojAndFalseForEmptyDir()
    {
        var provider = new DotNetLaunchProvider();
        Assert.False(provider.CanHandle(_tempDir));

        var projDir = Path.Combine(_tempDir, "App");
        Directory.CreateDirectory(projDir);
        File.WriteAllText(Path.Combine(projDir, "App.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net9.0</TargetFramework></PropertyGroup>
            </Project>
            """);

        Assert.True(provider.CanHandle(_tempDir));
    }

    [Fact]
    public async Task DiscoverProfilesAsync_LoadsLaunchSettingsAndSynthesizesDefaultsAndSkipsLibraries()
    {
        // 1) Web project with Properties/launchSettings.json
        var webDir = Path.Combine(_tempDir, "WebApi");
        Directory.CreateDirectory(Path.Combine(webDir, "Properties"));
        File.WriteAllText(Path.Combine(webDir, "WebApi.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net9.0</TargetFramework></PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(webDir, "Properties", "launchSettings.json"), """
            {
              "profiles": {
                "http": {
                  "commandName": "Project",
                  "applicationUrl": "http://localhost:5200",
                  "environmentVariables": { "ASPNETCORE_ENVIRONMENT": "Development" }
                }
              }
            }
            """);

        // 2) Console app without launchSettings.json
        var consoleDir = Path.Combine(_tempDir, "Cli");
        Directory.CreateDirectory(consoleDir);
        File.WriteAllText(Path.Combine(consoleDir, "Cli.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net9.0</TargetFramework></PropertyGroup>
            </Project>
            """);

        // 3) Class library (should be skipped)
        var libDir = Path.Combine(_tempDir, "SharedLib");
        Directory.CreateDirectory(libDir);
        File.WriteAllText(Path.Combine(libDir, "SharedLib.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net9.0</TargetFramework></PropertyGroup>
            </Project>
            """);

        // 4) Ignored bin/ project (should be skipped)
        var binDir = Path.Combine(_tempDir, "bin", "Debug");
        Directory.CreateDirectory(binDir);
        File.WriteAllText(Path.Combine(binDir, "Ghost.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net9.0</TargetFramework></PropertyGroup>
            </Project>
            """);

        var provider = new DotNetLaunchProvider();
        var profiles = await provider.DiscoverProfilesAsync(_tempDir);

        Assert.Equal(2, profiles.Count);
        Assert.Equal("http", profiles[0].Name);
        Assert.True(profiles[0].IsFromLaunchSettings);
        Assert.Equal("WebApi", profiles[0].ProjectName);
        Assert.Equal(["http://localhost:5200"], profiles[0].ApplicationUrls);

        Assert.Equal("Cli", profiles[1].Name);
        Assert.False(profiles[1].IsFromLaunchSettings);
        Assert.Equal("Cli", profiles[1].ProjectName);
    }
}
