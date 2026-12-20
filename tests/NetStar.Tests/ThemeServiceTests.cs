using NetStar.Core.Themes;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class ThemeServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"netstar-theme-tests-{Guid.NewGuid():N}");

    public ThemeServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void BuiltInThemes_AreAvailableByDefault()
    {
        var service = new ThemeService([_tempDir]);

        Assert.Equal(BuiltInThemes.DarkId, service.CurrentTheme.Id);
        Assert.Contains(service.AvailableThemes, t => t.Id == BuiltInThemes.DarkId);
        Assert.Contains(service.AvailableThemes, t => t.Id == BuiltInThemes.LightId);
        Assert.Contains(service.AvailableThemes, t => t.Id == BuiltInThemes.CatppuccinMochaId);
        Assert.Contains(service.AvailableThemes, t => t.Id == BuiltInThemes.CatppuccinLatteId);
        Assert.Contains(service.AvailableThemes, t => t.Id == BuiltInThemes.DraculaId);
        Assert.Contains(service.AvailableThemes, t => t.Id == BuiltInThemes.TokyoNightId);
        Assert.Contains(service.AvailableThemes, t => t.Id == BuiltInThemes.NordId);
        Assert.Contains(service.AvailableThemes, t => t.Id == BuiltInThemes.GruvboxDarkId);
        Assert.Contains(service.AvailableThemes, t => t.Id == BuiltInThemes.HackermanId);
        Assert.Contains(service.AvailableThemes, t => t.Id == BuiltInThemes.MatrixId);
        Assert.Equal(10, service.AvailableThemes.Count);
        Assert.NotNull(BuiltInThemes.Dark.Icons);
        Assert.NotNull(BuiltInThemes.Light.Icons);
        Assert.Contains("folder", BuiltInThemes.Dark.Icons.Keys);
        Assert.Contains("file", BuiltInThemes.Dark.Icons.Keys);
        Assert.Contains("folder", BuiltInThemes.Light.Icons.Keys);
        Assert.Contains("file", BuiltInThemes.Light.Icons.Keys);
    }

    [Fact]
    public void SetTheme_RaisesThemeChanged_WhenThemeExists()
    {
        var service = new ThemeService([_tempDir]);
        ThemeDefinition? changed = null;
        service.ThemeChanged += (_, t) => changed = t;

        var result = service.SetTheme(BuiltInThemes.LightId);

        Assert.True(result);
        Assert.NotNull(changed);
        Assert.Equal(BuiltInThemes.LightId, changed.Id);
        Assert.Equal(BuiltInThemes.LightId, service.CurrentTheme.Id);
    }

    [Fact]
    public void SetTheme_ReturnsFalse_WhenThemeDoesNotExist()
    {
        var service = new ThemeService([_tempDir]);

        var result = service.SetTheme("nonexistent.theme");

        Assert.False(result);
        Assert.Equal(BuiltInThemes.DarkId, service.CurrentTheme.Id);
    }

    [Fact]
    public void CustomThemeFile_MergesWithBaseAndIgnoresInvalidColors()
    {
        var themePath = Path.Combine(_tempDir, "custom.json");
        File.WriteAllText(themePath, """
            {
              "id": "custom.solar",
              "name": "Custom Solar",
              "base": "light",
              "colors": {
                "background": "#FDF6E3",
                "foreground": "not-a-color"
              },
              "tokens": {
                "syntax.keyword": "#859900"
              },
              "icons": {
                "file.csharp": "M1 1h10v10H1z",
                "folder": "   "
              }
            }
            """);

        var service = new ThemeService([_tempDir]);
        Assert.True(service.SetTheme("custom.solar"));

        var theme = service.CurrentTheme;
        Assert.Equal("Custom Solar", theme.Name);
        Assert.Equal("light", theme.Base);
        Assert.Equal("#FDF6E3", theme.Colors["background"]);
        // Invalid token falls back to base light theme
        Assert.Equal(BuiltInThemes.Light.Colors["foreground"], theme.Colors["foreground"]);
        // Missing token falls back to base light theme
        Assert.Equal(BuiltInThemes.Light.Colors["primary"], theme.Colors["primary"]);
        Assert.Equal("#859900", theme.Tokens["syntax.keyword"]);
        Assert.NotNull(theme.Icons);
        Assert.Equal("M1 1h10v10H1z", theme.Icons["file.csharp"]);
        // Blank icon definition falls back to base theme icon
        Assert.Equal(BuiltInThemes.DefaultIcons["folder"], theme.Icons["folder"]);
    }

    [Fact]
    public void MalformedThemeFile_IsIgnoredWithoutThrowing()
    {
        File.WriteAllText(Path.Combine(_tempDir, "broken.json"), "{ this is not valid json");

        var service = new ThemeService([_tempDir]);

        Assert.Equal(10, service.AvailableThemes.Count);
        Assert.Equal(BuiltInThemes.DarkId, service.CurrentTheme.Id);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
