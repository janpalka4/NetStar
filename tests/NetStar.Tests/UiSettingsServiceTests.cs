using NetStar.Core.Settings;
using Xunit;

namespace NetStar.Tests;

public sealed class UiSettingsServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"netstar-ui-tests-{Guid.NewGuid():N}");
    private readonly string _storagePath;

    public UiSettingsServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
        _storagePath = Path.Combine(_tempDir, "ui-settings.json");
    }

    [Fact]
    public void DefaultScale_IsOne_WhenFileDoesNotExist()
    {
        var service = new UiSettingsService(_storagePath);

        Assert.Equal(1.0, service.UiScale);
    }

    [Fact]
    public void SetUiScale_ClampsToAllowedRange_AndRaisesEvent()
    {
        var service = new UiSettingsService(_storagePath);
        double? lastValue = null;
        service.UiScaleChanged += (_, s) => lastValue = s;

        Assert.Equal(UiSettingsService.MaxScale, service.SetUiScale(5.0));
        Assert.Equal(UiSettingsService.MaxScale, lastValue);

        Assert.Equal(UiSettingsService.MinScale, service.SetUiScale(0.1));
        Assert.Equal(UiSettingsService.MinScale, lastValue);
    }

    [Fact]
    public void IncreaseDecreaseReset_UpdateScaleAndPersist()
    {
        var service = new UiSettingsService(_storagePath);

        Assert.Equal(1.1, service.IncreaseScale());
        Assert.Equal(1.2, service.IncreaseScale());
        Assert.Equal(1.1, service.DecreaseScale());

        var reloaded = new UiSettingsService(_storagePath);
        Assert.Equal(1.1, reloaded.UiScale);

        Assert.Equal(1.0, reloaded.ResetScale());
        Assert.Equal(1.0, new UiSettingsService(_storagePath).UiScale);
    }

    [Fact]
    public void CorruptSettingsFile_FallsBackToDefaultScale()
    {
        File.WriteAllText(_storagePath, "{ invalid json");

        var service = new UiSettingsService(_storagePath);

        Assert.Equal(UiSettingsService.DefaultScale, service.UiScale);
        Assert.Equal(UiSettingsService.DefaultEditorFontFamily, service.EditorFontFamily);
        Assert.Equal(UiSettingsService.DefaultEditorFontSize, service.EditorFontSize);
    }

    [Fact]
    public void EditorFontSettings_Persist_Clamp_AndRaiseEvent()
    {
        var service = new UiSettingsService(_storagePath);
        EditorFontSettings? lastFont = null;
        service.EditorFontChanged += (_, font) => lastFont = font;

        Assert.Equal("Fira Code", service.SetEditorFontFamily("  Fira Code  "));
        Assert.Equal(UiSettingsService.MaxEditorFontSize, service.SetEditorFontSize(99));
        Assert.Equal(UiSettingsService.MinEditorFontSize, service.SetEditorFontSize(2));
        Assert.Equal(16, service.SetEditorFontSize(16));
        Assert.NotNull(lastFont);
        Assert.Equal("Fira Code", lastFont!.FontFamily);
        Assert.Equal(16, lastFont.FontSize);

        var reloaded = new UiSettingsService(_storagePath);
        Assert.Equal("Fira Code", reloaded.EditorFontFamily);
        Assert.Equal(16, reloaded.EditorFontSize);

        reloaded.ResetEditorFont();
        Assert.Equal(UiSettingsService.DefaultEditorFontFamily, reloaded.EditorFontFamily);
        Assert.Equal(UiSettingsService.DefaultEditorFontSize, reloaded.EditorFontSize);
    }

    [Fact]
    public void ThemeId_PersistsAcrossReloads()
    {
        var service = new UiSettingsService(_storagePath);
        Assert.Equal(UiSettingsService.DefaultThemeId, service.ThemeId);

        Assert.Equal("netstar.catppuccin-mocha", service.SetThemeId("  netstar.catppuccin-mocha  "));

        var reloaded = new UiSettingsService(_storagePath);
        Assert.Equal("netstar.catppuccin-mocha", reloaded.ThemeId);
    }

    [Fact]
    public void ShowWhitespace_PersistsAndRaisesEvent()
    {
        var service = new UiSettingsService(_storagePath);
        Assert.False(service.ShowWhitespace);

        bool? lastValue = null;
        service.ShowWhitespaceChanged += (_, value) => lastValue = value;

        Assert.True(service.SetShowWhitespace(true));
        Assert.True(lastValue);

        var reloaded = new UiSettingsService(_storagePath);
        Assert.True(reloaded.ShowWhitespace);

        Assert.False(reloaded.SetShowWhitespace(false));
        Assert.False(new UiSettingsService(_storagePath).ShowWhitespace);
    }

    [Fact]
    public void InsertSpaces_PersistsAndRaisesEvent()
    {
        var service = new UiSettingsService(_storagePath);
        Assert.True(service.InsertSpaces);

        bool? lastValue = null;
        service.InsertSpacesChanged += (_, value) => lastValue = value;

        Assert.False(service.SetInsertSpaces(false));
        Assert.False(lastValue);

        var reloaded = new UiSettingsService(_storagePath);
        Assert.False(reloaded.InsertSpaces);

        Assert.True(reloaded.SetInsertSpaces(true));
        Assert.True(new UiSettingsService(_storagePath).InsertSpaces);
    }

    [Fact]
    public void WordWrap_PersistsAndRaisesEvent()
    {
        var service = new UiSettingsService(_storagePath);
        Assert.False(service.WordWrap);

        bool? lastValue = null;
        service.WordWrapChanged += (_, value) => lastValue = value;

        Assert.True(service.SetWordWrap(true));
        Assert.True(lastValue);

        var reloaded = new UiSettingsService(_storagePath);
        Assert.True(reloaded.WordWrap);

        Assert.False(reloaded.SetWordWrap(false));
        Assert.False(new UiSettingsService(_storagePath).WordWrap);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
