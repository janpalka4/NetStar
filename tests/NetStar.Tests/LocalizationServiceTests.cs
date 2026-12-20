using NetStar.Core.Localization;
using NetStar.Core.Settings;
using Xunit;

namespace NetStar.Tests;

public sealed class LocalizationServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"netstar-loc-tests-{Guid.NewGuid():N}");

    public LocalizationServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void DefaultLanguages_ContainEnglishAndCzech_AndSupportCzAlias()
    {
        var service = new LocalizationService();

        Assert.Equal("en", service.CurrentLanguage);
        Assert.Equal("File", service.Get("menu.file"));
        Assert.Contains(service.AvailableLanguages, l => l.Code == "en");
        Assert.Contains(service.AvailableLanguages, l => l.Code == "cs");

        string? changedTo = null;
        service.LanguageChanged += (_, code) => changedTo = code;

        Assert.True(service.SetLanguage("cz"));
        Assert.Equal("cs", service.CurrentLanguage);
        Assert.Equal("cs", changedTo);
        Assert.Equal("Soubor", service.Get("menu.file"));
    }

    [Fact]
    public void MissingKey_FallsBackToEnglish_ThenKeyItself()
    {
        var customFile = Path.Combine(_tempDir, "de.json");
        File.WriteAllText(customFile, """
        {
          "code": "de",
          "name": "Deutsch",
          "strings": {
            "menu.file": "Datei"
          }
        }
        """);

        var service = new LocalizationService([_tempDir]);
        Assert.True(service.SetLanguage("de"));
        Assert.Equal("Datei", service.Get("menu.file"));
        Assert.Equal("Edit", service.Get("menu.edit"));
        Assert.Equal("non.existent.key", service.Get("non.existent.key"));
    }

    [Fact]
    public void CorruptLocaleFile_IsSafelyIgnored()
    {
        var corruptFile = Path.Combine(_tempDir, "broken.json");
        File.WriteAllText(corruptFile, "{ not valid json");

        var service = new LocalizationService([_tempDir]);

        Assert.Equal("en", service.CurrentLanguage);
        Assert.Equal("File", service.Get("menu.file"));
    }

    [Fact]
    public void Format_AndUiSettingsPersistence_WorkAsExpected()
    {
        var service = new LocalizationService(initialLanguage: "cs");
        Assert.Equal("Uloženo: Program.cs", service.Format("status.fileSaved", "Program.cs"));

        var settingsPath = Path.Combine(_tempDir, "ui-settings.json");
        var settings = new UiSettingsService(settingsPath);
        Assert.Equal("en", settings.Language);

        Assert.Equal("cs", settings.SetLanguage("cz"));
        var reloaded = new UiSettingsService(settingsPath);
        Assert.Equal("cs", reloaded.Language);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
