using NetStar.Plugin.CSharp;
using Xunit;

namespace NetStar.Tests;

public sealed class LaunchSettingsParserTests
{
    [Fact]
    public void ParseJson_ParsesStandardAspNetCoreProfiles()
    {
        const string json = """
        {
          "$schema": "https://json.schemastore.org/launchsettings.json",
          "profiles": {
            "http": {
              "commandName": "Project",
              "dotnetRunMessages": true,
              "launchBrowser": true,
              "launchUrl": "swagger",
              "applicationUrl": "http://localhost:5000;http://127.0.0.1:5001",
              "commandLineArgs": "--urls http://localhost:5000",
              "environmentVariables": {
                "ASPNETCORE_ENVIRONMENT": "Development",
                "CUSTOM_PORT": 8080,
                "FEATURE_FLAG": true
              }
            },
            "https": {
              "commandName": "Project",
              "launchBrowser": false,
              "applicationUrl": "https://localhost:7001;http://localhost:5000",
              "environmentVariables": {
                "ASPNETCORE_ENVIRONMENT": "Staging"
              }
            }
          }
        }
        """;

        var profiles = LaunchSettingsParser.ParseJson(
            json,
            sourceFilePath: "/repo/MyApi/Properties/launchSettings.json",
            projectName: "MyApi",
            projectPath: "/repo/MyApi/MyApi.csproj",
            defaultWorkingDirectory: "/repo/MyApi");

        Assert.Equal(2, profiles.Count);

        var http = profiles[0];
        Assert.Equal("http", http.Name);
        Assert.Equal("MyApi", http.ProjectName);
        Assert.Equal("MyApi: http", http.DisplayName);
        Assert.Equal("Project", http.CommandName);
        Assert.True(http.LaunchBrowser);
        Assert.Equal("swagger", http.LaunchUrl);
        Assert.Equal("--urls http://localhost:5000", http.CommandLineArgs);
        Assert.Equal("/repo/MyApi", http.WorkingDirectory);
        Assert.Equal(["http://localhost:5000", "http://127.0.0.1:5001"], http.ApplicationUrls);
        Assert.Equal("Development", http.EnvironmentVariables["ASPNETCORE_ENVIRONMENT"]);
        Assert.Equal("8080", http.EnvironmentVariables["CUSTOM_PORT"]);
        Assert.Equal("true", http.EnvironmentVariables["FEATURE_FLAG"]);
        Assert.True(http.IsFromLaunchSettings);

        var https = profiles[1];
        Assert.Equal("https", https.Name);
        Assert.False(https.LaunchBrowser);
        Assert.Equal("Staging", https.EnvironmentVariables["ASPNETCORE_ENVIRONMENT"]);
    }

    [Fact]
    public void ParseJson_SupportsCommentsTrailingCommasAndExecutableProfile()
    {
        const string json = """
        {
          // JSON comment allowed by Rider / VS
          "profiles": {
            "CustomTool": {
              "commandName": "Executable",
              "executablePath": "/usr/local/bin/mytool",
              "workingDirectory": "/tmp/work",
              "commandLineArgs": "--verbose",
            },
          },
        }
        """;

        var profiles = LaunchSettingsParser.ParseJson(json);

        var profile = Assert.Single(profiles);
        Assert.Equal("CustomTool", profile.Name);
        Assert.Equal("Executable", profile.CommandName);
        Assert.Equal("/usr/local/bin/mytool", profile.ExecutablePath);
        Assert.Equal("/tmp/work", profile.WorkingDirectory);
        Assert.Equal("--verbose", profile.CommandLineArgs);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json at all")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void ParseJson_ReturnsEmptyForInvalidOrMissingProfiles(string json)
    {
        var profiles = LaunchSettingsParser.ParseJson(json);
        Assert.Empty(profiles);
    }
}
