using System.IO;
using VpnClient.App.Localization;
using VpnClient.App.Mvvm;
using VpnClient.App.Theming;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Settings;

namespace VpnClient.App.ViewModels;

public enum SettingsSection
{
    General,
    Connection,
    Appearance,
    About,
}

public sealed record SettingsSectionItem(SettingsSection Section, string Label);

/// <summary>
/// Страница настроек (ТЗ §13.1): черновик пользовательских настроек с явным
/// «Apply changes» и «Restore defaults». Интервалы и служебные поля не трогирует.
/// </summary>
public sealed class SettingsViewModel : ObservableObject, IDisposable
{
    /// <summary>Индексы совпадают: значения → подписи.</summary>
    public static readonly IReadOnlyList<string> LanguageValues = ["en", "es"];

    public static readonly IReadOnlyList<string> LanguageNames = ["English", "Español"];

    public static readonly IReadOnlyList<string> ThemeValues = [ThemeManager.Dark, ThemeManager.Light, ThemeManager.System];

    private readonly ISettingsService _settingsService;
    private readonly Action<string> _onThemeChanged;
    private readonly Action<AppSettings> _onApplied;
    private AppSettings _applied = new();
    private bool _loadedOnce;
    private SettingsSection _selectedSection = SettingsSection.General;
    private int _languageIndex;
    private int _themeIndex;
    private bool _startWithWindows;
    private bool _minimizeToTray;
    private bool _autoConnect;
    private IReadOnlyList<SettingsSectionItem> _sections = [];
    private IReadOnlyList<string> _themeNames = [];
    private string? _errorKey;

    public SettingsViewModel(ISettingsService settingsService, Action<string> onThemeChanged, Action<AppSettings> onApplied)
    {
        _settingsService = settingsService;
        _onThemeChanged = onThemeChanged;
        _onApplied = onApplied;
        ApplyCommand = new RelayCommand(() => _ = ApplyAsync(), () => IsDirty);
        RestoreDefaultsCommand = new RelayCommand(RestoreDefaults);
        Strings.LanguageChanged += OnLanguageChanged;
        Load(new AppSettings());
        RefreshTexts();
    }

    public RelayCommand ApplyCommand { get; }

    public RelayCommand RestoreDefaultsCommand { get; }

    public IReadOnlyList<SettingsSectionItem> Sections
    {
        get => _sections;
        private set => Set(ref _sections, value);
    }

    /// <summary>Подписи темы — в порядке <see cref="ThemeValues"/>.</summary>
    public IReadOnlyList<string> ThemeNames
    {
        get => _themeNames;
        private set => Set(ref _themeNames, value);
    }

    public IReadOnlyList<string> Languages => LanguageNames;

    /// <summary>Версия продукта для раздела «About» («0.1.0»).</summary>
    public string ProductVersion
    {
        get
        {
            var version = typeof(SettingsViewModel).Assembly.GetName().Version ?? new Version();
            return $"{version.Major}.{version.Minor}.{version.Build}";
        }
    }

    public SettingsSection SelectedSection
    {
        get => _selectedSection;
        set
        {
            if (Set(ref _selectedSection, value))
            {
                Raise(nameof(SelectedSectionItem));
            }
        }
    }

    /// <summary>Выбранный пункт меню разделов (для ListBox: сам раздел — enum, элементы — записи с подписью).</summary>
    public SettingsSectionItem? SelectedSectionItem
    {
        get => _sections.FirstOrDefault(item => item.Section == _selectedSection);
        set
        {
            if (value is not null)
            {
                SelectedSection = value.Section;
            }
        }
    }

    public int SelectedLanguageIndex
    {
        get => _languageIndex;
        set
        {
            if (Set(ref _languageIndex, value))
            {
                Raise(nameof(IsDirty));
            }
        }
    }

    public int SelectedThemeIndex
    {
        get => _themeIndex;
        set
        {
            if (Set(ref _themeIndex, value))
            {
                Raise(nameof(IsDirty));
            }
        }
    }

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set
        {
            if (Set(ref _startWithWindows, value))
            {
                Raise(nameof(IsDirty));
            }
        }
    }

    public bool MinimizeToTray
    {
        get => _minimizeToTray;
        set
        {
            if (Set(ref _minimizeToTray, value))
            {
                Raise(nameof(IsDirty));
            }
        }
    }

    public bool AutoConnectOnLaunch
    {
        get => _autoConnect;
        set
        {
            if (Set(ref _autoConnect, value))
            {
                Raise(nameof(IsDirty));
            }
        }
    }

    /// <summary>Черновик отличается от применённых настроек.</summary>
    public bool IsDirty => _languageIndex != LanguageIndexOf(_applied.Language)
        || _themeIndex != ThemeIndexOf(_applied.Theme)
        || _startWithWindows != _applied.StartWithWindows
        || _minimizeToTray != _applied.MinimizeToTray
        || _autoConnect != _applied.AutoConnectOnLaunch;

    /// <summary>Ошибка загрузки/сохранения — короткое сообщение вместо падения страницы.</summary>
    public string? ErrorMessage => _errorKey is null ? null : Strings.Get(_errorKey);

    /// <summary>Загружает настройки в черновик один раз — при первом открытии страницы.</summary>
    public async Task EnsureLoadedAsync()
    {
        if (_loadedOnce)
        {
            return;
        }

        _loadedOnce = true;
        try
        {
            Load(await _settingsService.LoadAsync());
            ErrorKey = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorKey = Strings.Keys.SettingsLoadError;
        }
    }

    private async Task ApplyAsync()
    {
        try
        {
            var settings = await _settingsService.LoadAsync();
            settings.Language = LanguageValues[Math.Clamp(_languageIndex, 0, LanguageValues.Count - 1)];
            settings.Theme = ThemeValues[Math.Clamp(_themeIndex, 0, ThemeValues.Count - 1)];
            settings.StartWithWindows = _startWithWindows;
            settings.MinimizeToTray = _minimizeToTray;
            settings.AutoConnectOnLaunch = _autoConnect;
            await _settingsService.SaveAsync(settings);

            _applied = settings;
            ErrorKey = null;
            Strings.SetLanguage(settings.Language);
            _onThemeChanged(settings.Theme);
            _onApplied(settings);
            Raise(nameof(IsDirty));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorKey = Strings.Keys.SettingsSaveError;
        }
    }

    /// <summary>Сброс черновика к значениям по умолчанию; применяется только через «Apply changes».</summary>
    private void RestoreDefaults() => ReadIntoDraft(new AppSettings());

    private void Load(AppSettings settings)
    {
        _applied = settings;
        ReadIntoDraft(settings);
    }

    private void ReadIntoDraft(AppSettings settings)
    {
        _languageIndex = LanguageIndexOf(settings.Language);
        _themeIndex = ThemeIndexOf(settings.Theme);
        _startWithWindows = settings.StartWithWindows;
        _minimizeToTray = settings.MinimizeToTray;
        _autoConnect = settings.AutoConnectOnLaunch;
        Raise(nameof(SelectedLanguageIndex));
        Raise(nameof(SelectedThemeIndex));
        Raise(nameof(StartWithWindows));
        Raise(nameof(MinimizeToTray));
        Raise(nameof(AutoConnectOnLaunch));
        Raise(nameof(IsDirty));
    }

    private void RefreshTexts()
    {
        Sections =
        [
            new(SettingsSection.General, Strings.Get(Strings.Keys.SectionGeneral)),
            new(SettingsSection.Connection, Strings.Get(Strings.Keys.SectionConnection)),
            new(SettingsSection.Appearance, Strings.Get(Strings.Keys.SectionAppearance)),
            new(SettingsSection.About, Strings.Get(Strings.Keys.SectionAbout)),
        ];
        ThemeNames =
        [
            Strings.Get(Strings.Keys.ThemeDark),
            Strings.Get(Strings.Keys.ThemeLight),
            Strings.Get(Strings.Keys.ThemeSystem),
        ];
        Raise(nameof(SelectedSectionItem));
    }

    /// <summary>Повторно применяет сохранённую тему (например, «system» при возврате фокуса окну).</summary>
    public void RefreshTheme() => _onThemeChanged(_applied.Theme);

    private void OnLanguageChanged() => RefreshTexts();

    private string? ErrorKey
    {
        get => _errorKey;
        set
        {
            if (Set(ref _errorKey, value))
            {
                Raise(nameof(ErrorMessage));
            }
        }
    }

    private static int LanguageIndexOf(string? language) => language == "es" ? 1 : 0;

    private static int ThemeIndexOf(string? theme)
    {
        for (var i = 0; i < ThemeValues.Count; i++)
        {
            if (ThemeValues[i] == theme)
            {
                return i;
            }
        }

        return 0;
    }

    public void Dispose() => Strings.LanguageChanged -= OnLanguageChanged;
}
