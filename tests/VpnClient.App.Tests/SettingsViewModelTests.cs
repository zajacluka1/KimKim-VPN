using VpnClient.App.Localization;
using VpnClient.App.ViewModels;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Services;
using VpnClient.Core.Settings;

namespace VpnClient.App.Tests;

/// <summary>Страница настроек: черновик, явное применение, восстановление значений по умолчанию.</summary>
public sealed class SettingsViewModelTests : IDisposable
{
    private sealed class RecordingSettingsService(AppSettings initial) : ISettingsService
    {
        public AppSettings Current { get; private set; } = initial;

        public int Saves { get; private set; }

        public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current.Clone());

        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
        {
            Current = settings.Clone();
            Saves++;
            return Task.CompletedTask;
        }
    }

    private readonly RecordingSettingsService _settings = new(new AppSettings
    {
        Language = "es",
        Theme = "light",
        AutoConnectOnLaunch = true,
        MinimizeToTray = false,
        CatalogRefreshMinutes = 30, // служебное поле: страница настроек его не трогает
    });

    private readonly List<string> _themes = [];

    private readonly List<AppSettings> _applied = [];

    private readonly ManualTicker _ticker = new();

    private readonly MainViewModel _viewModel;

    public SettingsViewModelTests()
    {
        _viewModel = new MainViewModel(
            new FakeCatalog(),
            new FakeConnectionManager(),
            new VpnStateMachine(),
            _settings,
            _ticker,
            onThemeChanged: _themes.Add,
            onSettingsApplied: _applied.Add);
    }

    private SettingsViewModel Page => _viewModel.SettingsPage;

    [Fact]
    public async Task Stored_settings_are_loaded_into_the_draft_once()
    {
        Assert.False(Page.IsDirty); // до загрузки черновик = значения по умолчанию

        await Page.EnsureLoadedAsync();

        Assert.Equal(1, Page.SelectedLanguageIndex);
        Assert.Equal(1, Page.SelectedThemeIndex);
        Assert.True(Page.AutoConnectOnLaunch);
        Assert.False(Page.MinimizeToTray);
        Assert.False(Page.IsDirty);

        Page.SelectedThemeIndex = 2;
        await Page.EnsureLoadedAsync(); // повторная загрузка не затирает черновик
        Assert.Equal(2, Page.SelectedThemeIndex);
        Assert.True(Page.IsDirty);
    }

    [Fact]
    public async Task Apply_persists_user_settings_and_notifies_theme_and_shell()
    {
        await Page.EnsureLoadedAsync();
        Page.SelectedThemeIndex = 2;
        Page.StartWithWindows = true;
        Assert.True(Page.IsDirty);
        Assert.True(Page.ApplyCommand.CanExecute(null));

        Page.ApplyCommand.Execute(null);
        await UntilSavedAsync();

        Assert.Equal("system", _settings.Current.Theme);
        Assert.True(_settings.Current.StartWithWindows);
        Assert.True(_settings.Current.AutoConnectOnLaunch);            // не тронуто
        Assert.Equal("es", _settings.Current.Language);                // не тронуто
        Assert.Equal(30, _settings.Current.CatalogRefreshMinutes);     // служебные поля сохранены
        Assert.Equal(["system"], _themes.ToArray());
        Assert.Single(_applied);
        Assert.False(Page.IsDirty);
        Assert.False(Page.ApplyCommand.CanExecute(null));
        Assert.Null(Page.ErrorMessage);
    }

    [Fact]
    public async Task Restore_defaults_changes_only_the_draft_until_applied()
    {
        await Page.EnsureLoadedAsync();
        var languageBefore = Strings.Language; // язык меняет только Apply, не загрузка и не Restore

        Page.RestoreDefaultsCommand.Execute(null);

        Assert.Equal(0, Page.SelectedLanguageIndex);
        Assert.Equal(0, Page.SelectedThemeIndex);
        Assert.False(Page.AutoConnectOnLaunch);
        Assert.True(Page.MinimizeToTray);
        Assert.True(Page.IsDirty);
        Assert.Empty(_themes);                        // ничего не применено
        Assert.Equal("es", _settings.Current.Language);
        Assert.Equal("light", _settings.Current.Theme);
        Assert.Equal(languageBefore, Strings.Language);

        Page.ApplyCommand.Execute(null);
        await UntilSavedAsync();

        Assert.Equal("en", _settings.Current.Language);
        Assert.Equal("dark", _settings.Current.Theme);
        Assert.False(_settings.Current.AutoConnectOnLaunch);
        Assert.True(_settings.Current.MinimizeToTray);
        Assert.Equal("en", Strings.Language); // значения по умолчанию применены
    }

    [Fact]
    public async Task Language_switch_rewrites_section_and_theme_captions()
    {
        await Page.EnsureLoadedAsync();
        Assert.Equal(Strings.Get(Strings.Keys.SectionGeneral), Page.Sections[0].Label);

        Page.SelectedSection = SettingsSection.Appearance;
        Page.SelectedLanguageIndex = 0;
        Page.ApplyCommand.Execute(null);
        await UntilSavedAsync();

        Assert.Equal("Appearance", Page.Sections[2].Label);
        Assert.Equal(new[] { "Dark", "Light", "System" }, Page.ThemeNames);
        Assert.Equal(SettingsSection.Appearance, Page.SelectedSectionItem?.Section);
    }

    [Fact]
    public async Task Sections_cover_all_pages_and_version_has_three_parts()
    {
        await Page.EnsureLoadedAsync();

        Assert.Equal(
            Enum.GetValues<SettingsSection>(),
            Page.Sections.Select(section => section.Section).ToArray());
        Assert.Matches(@"^\d+\.\d+\.\d+$", Page.ProductVersion);
    }

    private async Task UntilSavedAsync()
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (_settings.Saves == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(25);
        }

        Assert.True(_settings.Saves > 0, "Apply did not save settings");
    }

    public void Dispose()
    {
        _viewModel.Dispose();
        _ticker.Dispose();
        Strings.SetLanguage("en"); // Strings — статическое состояние процесса тестов
    }
}
