using System.Collections.ObjectModel;
using System.Net.Http;
using VpnClient.App.Localization;
using VpnClient.App.Mvvm;
using VpnClient.App.Services;
using VpnClient.Core;
using VpnClient.Core.Errors;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Core.Services;
using VpnClient.Core.Settings;
using VpnClient.Infrastructure.ServerCatalog;
using VpnClient.Vpn.Monitoring;

namespace VpnClient.App.ViewModels;

/// <summary>Страницы оболочки (левый рейл навигации).</summary>
public enum AppPage
{
    Home,
    Servers,
    Settings,
}

/// <summary>Семантика статуса для окраски (красный → янтарный → зелёный), производна от машины состояний.</summary>
public enum ConnectionStatusKind
{
    Idle,
    Busy,
    Protected,
    Stopping,
    Error,
}

/// <summary>
/// Готовность каталога серверов для выбранной страны: интерфейс различает «ещё проверяем»,
/// «можно подключаться», «в стране нет серверов» и «список не загрузился».
/// </summary>
public enum CatalogStatus
{
    /// <summary>Список страны ещё не получен или серверы ещё проверяются.</summary>
    Checking,

    /// <summary>Есть доступные серверы.</summary>
    Ready,

    /// <summary>Список получен и проверен, доступных серверов нет.</summary>
    EmptyCountry,

    /// <summary>Источник каталога недоступен и кэша нет.</summary>
    Failed,

    /// <summary>Проверка закончилась, доступных серверов нет ни в одной стране.</summary>
    NoServers,
}

public sealed record NavItem(AppPage Page, string Label);

/// <summary>
/// Главная ViewModel (§8): страны, серверы (только доступные, сортировка по
/// задержке, Unknown с «—» после измеренных), автоматический выбор с
/// гистерезисом, состояние из единой машины состояний, аптайм и трафик.
/// Она же — корневая ViewModel оболочки: навигация и страница «Home»;
/// данные страницы серверов и настроек — в дочерних <see cref="ServersPage"/>
/// и <see cref="SettingsPage"/>.
/// </summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private const double AutoSwitchImprovement = 0.9; // менять авто-сервер только при выигрыше >10%
    private const int QuickServerCount = 4;

    /// <summary>
    /// Столько стран подряд без списка означают «источник недоступен» (первый параллельный пакет
    /// загрузки): не ждём отказа по всем 53 странам, чтобы показать «Повторить».
    /// </summary>
    private const int CatalogFailureThreshold = 4;

    private readonly IServerCatalogProvider _catalog;
    private readonly IVpnConnectionManager _vpn;
    private readonly VpnStateMachine _state;
    private readonly ISettingsService _settingsService;
    private readonly ITicker _ticker;
    private readonly Func<string, Task> _onCountrySelected;
    private readonly Action<string> _onThemeChanged;
    private readonly Action<AppSettings> _onSettingsApplied;
    private readonly Func<Task>? _onRefreshRequested;
    private readonly Dictionary<string, List<VpnServer>> _serversByCountry = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CountryCheckResult> _checkResults = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _failedCountries = new(StringComparer.OrdinalIgnoreCase);
    private readonly IDisposable _uptimeSubscription;
    private DateTimeOffset? _connectedSince;
    private string? _lastAutoServerId;
    private bool _initialized;
    private bool _disposed;
    private bool _countriesLoaded;
    private bool _awaitingCountrySelection; // первый запуск без сохранённой страны
    private bool _autoConnectWhenReady;     // автоподключение при запуске ждёт первый доступный сервер
    private bool _retryUnderway;
    private int _connectInProgress;
    private VpnServer? _requestedServer;
    private (DateTimeOffset At, long Downloaded, long Uploaded)? _lastSample;
    private AppPage _currentPage = AppPage.Home;

    public MainViewModel(
        IServerCatalogProvider catalog,
        IVpnConnectionManager vpn,
        VpnStateMachine state,
        ISettingsService settingsService,
        ITicker ticker,
        Func<string, Task>? onCountrySelected = null,
        Action<string>? onThemeChanged = null,
        Action<AppSettings>? onSettingsApplied = null,
        Func<Task>? onRefreshRequested = null)
    {
        _catalog = catalog;
        _vpn = vpn;
        _state = state;
        _settingsService = settingsService;
        _ticker = ticker;
        _onCountrySelected = onCountrySelected ?? (_ => Task.CompletedTask);
        _onThemeChanged = onThemeChanged ?? (_ => { });
        _onSettingsApplied = onSettingsApplied ?? (_ => { });
        _onRefreshRequested = onRefreshRequested;

        ConnectCommand = new RelayCommand(() => _ = ConnectAsync(), () => CanConnect);
        DisconnectCommand = new RelayCommand(() => _ = DisconnectAsync(), () => CanDisconnect);
        OpenSettingsCommand = new RelayCommand(() => NavigateTo(AppPage.Settings));
        NavigateCommand = new RelayCommand<AppPage>(NavigateTo);
        SelectServerCommand = new RelayCommand<ServerViewModel>(SelectServer, server => server is not null);
        RetryCatalogCommand = new RelayCommand(() => _ = RetryCatalogAsync(), () => CanRetryCatalog && !_retryUnderway);
        ChooseCountryCommand = new RelayCommand(() => OpenCountryPickerRequested?.Invoke(this, EventArgs.Empty), () => CatalogStatus == CatalogStatus.EmptyCountry);
        ServersPage = new ServersViewModel(this);
        SettingsPage = new SettingsViewModel(settingsService, _onThemeChanged, _onSettingsApplied);
        Navigation = BuildNavigation();

        _state.StateChanged += OnStateChanged;
        Strings.LanguageChanged += OnLanguageChanged;
        _uptimeSubscription = _ticker.Subscribe(OnTick, TimeSpan.FromSeconds(1));
        RefreshSortOptions();
    }

    public event EventHandler? OpenCountryPickerRequested;

    public ObservableCollection<CountryViewModel> Countries { get; } = [];

    public ObservableCollection<ServerViewModel> Servers { get; } = [];

    /// <summary>Первые <see cref="QuickServerCount"/> серверов списка — «Quick connect» на главном экране.</summary>
    public ObservableCollection<ServerViewModel> QuickServers { get; } = [];

    /// <summary>Окно последних замеров скорости для мини-графика.</summary>
    public TrafficHistory Traffic { get; } = new();

    public ServersViewModel ServersPage { get; }

    public SettingsViewModel SettingsPage { get; }

    public RelayCommand ConnectCommand { get; }

    public RelayCommand DisconnectCommand { get; }

    public RelayCommand OpenSettingsCommand { get; }

    public RelayCommand<AppPage> NavigateCommand { get; }

    /// <summary>Выбрать конкретный сервер из «Quick connect»: ручной режим, без подключения.</summary>
    public RelayCommand<ServerViewModel> SelectServerCommand { get; }

    /// <summary>«Повторить» при недоступном источнике каталога: внеплановой проход службы обновления.</summary>
    public RelayCommand RetryCatalogCommand { get; }

    /// <summary>«Выбрать другую страну» при пустой выбранной стране: открыть список стран.</summary>
    public RelayCommand ChooseCountryCommand { get; }

    public IReadOnlyList<NavItem> Navigation { get; private set; } = [];

    public AppPage CurrentPage
    {
        get => _currentPage;
        private set
        {
            if (Set(ref _currentPage, value))
            {
                Raise(nameof(CurrentPageContent));
                Raise(nameof(CurrentNavigation));
            }
        }
    }

    /// <summary>ViewModel текущей страницы (подбирает DataTemplate): «Home» — сама MainViewModel.</summary>
    public object CurrentPageContent => CurrentPage switch
    {
        AppPage.Servers => ServersPage,
        AppPage.Settings => SettingsPage,
        _ => this,
    };

    public NavItem? CurrentNavigation
    {
        get => Navigation.FirstOrDefault(item => item.Page == CurrentPage);
        set
        {
            if (value is not null)
            {
                NavigateTo(value.Page);
            }
        }
    }

    public void NavigateTo(AppPage page)
    {
        if (CurrentPage == page)
        {
            return;
        }

        CurrentPage = page;
        if (page == AppPage.Settings)
        {
            _ = SettingsPage.EnsureLoadedAsync(); // ошибки загрузки показывает сама страница
        }
    }

    public void SelectServer(ServerViewModel? server)
    {
        if (server is null)
        {
            return;
        }

        IsAutoSelect = false;
        SelectedServer = server;
    }

    /// <summary>Страница серверов: подключение к выбранной строке — как к конкретному серверу.</summary>
    public async Task ConnectToAsync(ServerViewModel server)
    {
        IsAutoSelect = false;
        SelectedServer = server;
        if (CanConnect)
        {
            await ConnectAsync();
        }
    }

    /// <summary>Режимы сортировки списка серверов (§8.3).</summary>
    public enum ServerSortMode
    {
        Fastest,
        Name,
        LastCheck,
    }

    public sealed record SortOption(ServerSortMode Mode, string Title);

    public IReadOnlyList<SortOption> SortOptions { get; private set; } = [];

    private SortOption _selectedSort = null!;

    public SortOption SelectedSort
    {
        get => _selectedSort;
        set
        {
            if (Set(ref _selectedSort, value) && value is not null)
            {
                RebuildServersList(SelectedCountry?.Code ?? string.Empty);
            }
        }
    }

    private void RefreshSortOptions()
    {
        SortOptions =
        [
            new SortOption(ServerSortMode.Fastest, Strings.Get(Strings.Keys.SortByFastest)),
            new SortOption(ServerSortMode.Name, Strings.Get(Strings.Keys.SortByName)),
            new SortOption(ServerSortMode.LastCheck, Strings.Get(Strings.Keys.SortByLastCheck)),
        ];
        _selectedSort = _selectedSort is null
            ? SortOptions[0]
            : SortOptions.First(o => o.Mode == _selectedSort.Mode);
        Raise(nameof(SortOptions));
        Raise(nameof(SelectedSort));
    }

    private CountryViewModel? _selectedCountry;

    public CountryViewModel? SelectedCountry
    {
        get => _selectedCountry;
        set
        {
            if (Set(ref _selectedCountry, value) && value is not null)
            {
                _awaitingCountrySelection = false; // выбор пользователя важнее автоподбора
                RaiseCatalogStatus();
                _ = OnCountryChangedAsync(value.Code);
            }
        }
    }

    private ServerViewModel? _selectedServer;

    /// <summary>null — автоматический выбор (§8.2).</summary>
    public ServerViewModel? SelectedServer
    {
        get => _selectedServer;
        set
        {
            if (Set(ref _selectedServer, value))
            {
                if (_pickedServer is { } previous)
                {
                    previous.IsPicked = false;
                }

                _pickedServer = value;
                if (value is not null)
                {
                    value.IsPicked = true;
                }

                Raise(nameof(CanConnect));
                Raise(nameof(SubtitleText));
            }
        }
    }

    private ServerViewModel? _pickedServer;

    private bool _isAutoSelect = true;

    public bool IsAutoSelect
    {
        get => _isAutoSelect;
        set
        {
            if (Set(ref _isAutoSelect, value))
            {
                Raise(nameof(CanConnect));
                Raise(nameof(SubtitleText));
            }
        }
    }

    /// <summary>Есть ли цель для подключения (§7.6: кнопка неактивна без валидного сервера).</summary>
    public bool HasConnectTarget => IsAutoSelect
        ? Servers.Count > 0
        : SelectedServer is not null;

    public VpnConnectionState State => _state.Current;

    public string StateText => State switch
    {
        VpnConnectionState.Preparing => Strings.Get(Strings.Keys.Preparing),
        VpnConnectionState.Connecting => Strings.Get(Strings.Keys.Connecting),
        VpnConnectionState.Connected => Strings.Get(Strings.Keys.Connected),
        VpnConnectionState.Reconnecting => Strings.Get(Strings.Keys.Reconnecting),
        VpnConnectionState.Disconnecting => Strings.Get(Strings.Keys.Disconnecting),
        VpnConnectionState.Error => Strings.Get(Strings.Keys.ErrorState),
        _ => Strings.Get(Strings.Keys.Disconnected),
    };

    /// <summary>Надпись кнопки питания (§8.1): «Connect» / «Disconnect», в переходных состояниях — имя состояния.</summary>
    public string MainButtonText => IsBusy
        ? StateText
        : CanDisconnect
            ? Strings.Get(Strings.Keys.Disconnect)
            : Strings.Get(Strings.Keys.Connect);

    public ConnectionStatusKind StatusKind => State switch
    {
        VpnConnectionState.Preparing or VpnConnectionState.Connecting or VpnConnectionState.Reconnecting => ConnectionStatusKind.Busy,
        VpnConnectionState.Connected => ConnectionStatusKind.Protected,
        VpnConnectionState.Disconnecting => ConnectionStatusKind.Stopping,
        VpnConnectionState.Error => ConnectionStatusKind.Error,
        _ => ConnectionStatusKind.Idle,
    };

    /// <summary>Текст чипа статуса над кнопкой питания.</summary>
    public string StatusCaption => State switch
    {
        VpnConnectionState.Preparing or VpnConnectionState.Connecting => Strings.Get(Strings.Keys.StatusConnecting),
        VpnConnectionState.Connected => Strings.Get(Strings.Keys.Protected),
        VpnConnectionState.Reconnecting => Strings.Get(Strings.Keys.StatusReconnecting),
        VpnConnectionState.Disconnecting => Strings.Get(Strings.Keys.StatusDisconnecting),
        VpnConnectionState.Error => Strings.Get(Strings.Keys.ConnectionError),
        _ => Strings.Get(Strings.Keys.NotProtected),
    };

    /// <summary>
    /// Строка контекста под кнопкой питания: куда подключаемся / чем заняты. Пока подключиться
    /// нельзя (серверы проверяются, в стране нет серверов, список не загрузился) — причина.
    /// </summary>
    public string SubtitleText
    {
        get
        {
            var country = SelectedCountry?.DisplayName ?? string.Empty;
            return State switch
            {
                VpnConnectionState.Connected => Strings.Format(Strings.Keys.ConnectedToFormat, JoinLocation(country, ActiveServerName)),
                VpnConnectionState.Reconnecting => Strings.Get(Strings.Keys.RestoringConnection),
                VpnConnectionState.Preparing or VpnConnectionState.Connecting => IsAutoSelect
                    ? Strings.Format(Strings.Keys.ConnectingAutoFormat, country)
                    : Strings.Format(Strings.Keys.ConnectingManualFormat, JoinLocation(country, SelectedServer?.DisplayName)),
                VpnConnectionState.Disconnecting => Strings.Get(Strings.Keys.ClosingConnection),
                VpnConnectionState.Error => Strings.Get(Strings.Keys.ConnectionFailed),
                _ => CatalogStatusText,
            };
        }
    }

    /// <summary>
    /// Подзаголовок страницы серверов: «Germany · 12 available», пока страна не выбрана —
    /// состояние каталога одной строкой.
    /// </summary>
    public string ServersPageSubtitle => SelectedCountry is null
        ? CatalogStatusText
        : Strings.Format(Strings.Keys.AvailableFormat, SelectedCountry.DisplayName, Servers.Count);

    /// <summary>
    /// Итог прохода службы обновления всегда приходит раньше списка с его результатами
    /// (список доставляется пачками), поэтому страна считается проверенной по итогу,
    /// а «есть доступные, список ещё в пути» показывается как «проверяем» — без мигания
    /// «в стране нет серверов».
    /// </summary>
    public CatalogStatus CatalogStatus
    {
        get
        {
            if (IsCatalogSourceFailed)
            {
                return CatalogStatus.Failed;
            }

            if (SelectedCountry is { } country)
            {
                if (_checkResults.TryGetValue(country.Code, out var result))
                {
                    return result.AvailableServers > 0
                        ? (HasAvailableServers(country.Code) ? CatalogStatus.Ready : CatalogStatus.Checking)
                        : CatalogStatus.EmptyCountry;
                }

                return HasAvailableServers(country.Code) ? CatalogStatus.Ready : CatalogStatus.Checking;
            }

            // Страна ещё не выбрана (первый запуск): ждём первый доступный сервер; когда
            // отчитались все страны и серверов нет нигде — говорим об этом, а не крутим индикатор.
            if (_checkResults.Values.Any(result => result.AvailableServers > 0))
            {
                return CatalogStatus.Checking; // доступные уже найдены, список с ними ещё в пути — страна будет выбрана
            }

            return AreAllCountriesChecked ? CatalogStatus.NoServers : CatalogStatus.Checking;
        }
    }

    public bool IsCatalogChecking => CatalogStatus == CatalogStatus.Checking;

    public bool IsCountryEmpty => CatalogStatus == CatalogStatus.EmptyCountry;

    /// <summary>Проверка закончилась, доступных серверов нет ни в одной стране.</summary>
    public bool IsCatalogEmpty => CatalogStatus == CatalogStatus.NoServers;

    public bool IsCatalogFailed => CatalogStatus == CatalogStatus.Failed;

    /// <summary>Повторный проход имеет смысл, когда пользователю больше не на что опереться.</summary>
    public bool CanRetryCatalog => CatalogStatus is CatalogStatus.Failed or CatalogStatus.NoServers
        || (CatalogStatus == CatalogStatus.EmptyCountry && AreAllCountriesChecked && AvailableCountriesText is null);

    /// <summary>Текст состояния каталога одной строкой (причина выключенной кнопки питания).</summary>
    public string CatalogStatusText => CatalogStatus switch
    {
        CatalogStatus.Failed => Strings.Get(Strings.Keys.CatalogFailed),
        CatalogStatus.EmptyCountry => Strings.Format(Strings.Keys.NoServersInCountryFormat, SelectedCountry?.DisplayName ?? "—"),
        CatalogStatus.Checking => Strings.Get(Strings.Keys.CheckingServers),
        CatalogStatus.NoServers => Strings.Get(Strings.Keys.NoServers),
        _ => Strings.Get(Strings.Keys.RealIpVisible),
    };

    /// <summary>
    /// Подпись в поле страны, пока страна не выбрана. Обещает выбор только пока он правда идёт:
    /// после сбоя источника или когда серверов нет нигде — говорит об этом.
    /// </summary>
    public string LocationPlaceholder => CatalogStatus switch
    {
        CatalogStatus.Failed => Strings.Get(Strings.Keys.LocationUnavailable),
        CatalogStatus.NoServers => Strings.Get(Strings.Keys.NoServers),
        _ => Strings.Get(Strings.Keys.PickingLocation),
    };

    /// <summary>
    /// Страны, где сейчас есть доступные серверы (лучшая задержка первой), — подсказка, куда
    /// перейти, когда в выбранной стране серверов нет. null — таких стран пока нет.
    /// </summary>
    public string? AvailableCountriesText
    {
        get
        {
            var names = CountriesWithAvailableServers()
                .Take(3)
                .Select(entry => $"{entry.Country.DisplayName} · {entry.Available.Count}");
            var text = string.Join(", ", names);
            return text.Length == 0 ? null : Strings.Format(Strings.Keys.AvailableNowFormat, text);
        }
    }

    /// <summary>Подсказка под «в стране нет серверов»: куда перейти — или почему вариантов пока нет.</summary>
    public string EmptyCountryHint
    {
        get
        {
            if (AvailableCountriesText is { } available)
            {
                return available;
            }

            return AreAllCountriesChecked
                ? Strings.Get(Strings.Keys.NoServersAnywhere)
                : Strings.Get(Strings.Keys.StillCheckingOthers);
        }
    }

    /// <summary>Служба обновления отчиталась по всем странам справочника.</summary>
    private bool AreAllCountriesChecked => Countries.Count > 0 && Countries.All(country => _checkResults.ContainsKey(country.Code));

    /// <summary>
    /// Первый параллельный пакет загрузки не получил ни одного списка и серверов нет вообще.
    /// В маленьком справочнике (тесты) пакет равен числу стран.
    /// </summary>
    private bool IsCatalogSourceFailed => Countries.Count > 0
        && _failedCountries.Count >= Math.Min(CatalogFailureThreshold, Countries.Count)
        && _serversByCountry.Values.All(servers => servers.Count == 0);

    private bool HasAvailableServers(string countryCode)
        => _serversByCountry.TryGetValue(countryCode, out var servers) && servers.Any(server => server.IsAvailable);

    private List<(CountryViewModel Country, List<VpnServer> Available)> CountriesWithAvailableServers()
        => Countries
            .Select(country => (Country: country, Available: _serversByCountry.TryGetValue(country.Code, out var servers) ? servers.Where(server => server.IsAvailable).ToList() : []))
            .Where(entry => entry.Available.Count > 0)
            .OrderBy(entry => entry.Available.Min(server => server.LatencyMs ?? int.MaxValue))
            .ThenByDescending(entry => entry.Available.Count)
            .ThenBy(entry => entry.Country.DisplayName, StringComparer.InvariantCulture)
            .ToList();

    /// <summary>
    /// Результат прохода службы обновления по стране: известен и список, и итог проверок.
    /// По нему «ещё проверяем» превращается в «в стране нет серверов», «серверов нет нигде»
    /// или «источник недоступен».
    /// </summary>
    public void OnCountryCheckCompleted(CountryCheckResult result)
    {
        _checkResults[result.CountryCode] = result;
        if (result.RefreshFailed)
        {
            _failedCountries.Add(result.CountryCode);
        }
        else
        {
            _failedCountries.Remove(result.CountryCode);
        }

        RaiseCatalogStatus();
    }

    /// <summary>
    /// Первый запуск без сохранённой страны: как только появились первые доступные серверы,
    /// выбрать страну с самым быстрым из них. Выбор сохраняется как ручной и больше не меняется сам.
    /// </summary>
    private void TryAutoSelectCountry()
    {
        if (!_awaitingCountrySelection || !_countriesLoaded)
        {
            return;
        }

        var best = CountriesWithAvailableServers().Select(entry => entry.Country).FirstOrDefault();
        if (best is null)
        {
            return;
        }

        _awaitingCountrySelection = false;
        _selectedCountry = best;
        Raise(nameof(SelectedCountry));
        RaiseCatalogStatus();
        _ = OnCountryChangedAsync(best.Code);
    }

    /// <summary>Внеплановый проход по каталогу; пока идёт — снова «проверяем серверы».</summary>
    private async Task RetryCatalogAsync()
    {
        if (_retryUnderway)
        {
            return;
        }

        _retryUnderway = true;
        _failedCountries.Clear();
        _checkResults.Clear(); // прежние итоги проверок устарели: пока идёт проход — «проверяем»
        RaiseCatalogStatus();
        try
        {
            if (_onRefreshRequested is not null)
            {
                await _onRefreshRequested();
            }
        }
        catch (OperationCanceledException)
        {
            // Завершение приложения во время повтора: интерфейс уже неважен.
        }
        finally
        {
            _retryUnderway = false;
            RaiseCatalogStatus();
        }
    }

    private void RaiseCatalogStatus()
    {
        Raise(nameof(CatalogStatus));
        Raise(nameof(IsCatalogChecking));
        Raise(nameof(IsCountryEmpty));
        Raise(nameof(IsCatalogEmpty));
        Raise(nameof(IsCatalogFailed));
        Raise(nameof(CanRetryCatalog));
        Raise(nameof(CatalogStatusText));
        Raise(nameof(LocationPlaceholder));
        Raise(nameof(NoticeText));
        Raise(nameof(AvailableCountriesText));
        Raise(nameof(EmptyCountryHint));
        Raise(nameof(SubtitleText));
        Raise(nameof(ServersPageSubtitle));
        CommandRequery.Request(); // Connect / «Повторить» / «Выбрать другую страну» включаются сразу
    }

    private static string JoinLocation(string country, string? server)
        => string.IsNullOrEmpty(server) ? country : $"{country} · {server}";

    /// <summary>Id сервера активного подключения; null, когда отключены.</summary>
    public string? ActiveServerId { get; private set; }

    private string? _activeServerName;

    /// <summary>Имя сервера активного подключения (для подписи и чипа «Connected»).</summary>
    public string? ActiveServerName
    {
        get => _activeServerName;
        private set => Set(ref _activeServerName, value);
    }

    public bool CanConnect => State is VpnConnectionState.Disconnected or VpnConnectionState.Error
        && !_disposed
        && Volatile.Read(ref _connectInProgress) == 0
        && HasConnectTarget;

    public bool CanDisconnect => State is not (VpnConnectionState.Disconnected or VpnConnectionState.Error);

    public bool IsBusy => State is VpnConnectionState.Preparing
        or VpnConnectionState.Connecting
        or VpnConnectionState.Disconnecting
        or VpnConnectionState.Reconnecting;

    private string _uptimeText = "00:00:00";

    public string UptimeText
    {
        get => _uptimeText;
        private set => Set(ref _uptimeText, value);
    }

    private string _trafficText = "—";

    public string TrafficText
    {
        get => _trafficText;
        private set => Set(ref _trafficText, value);
    }

    private string _downloadSpeedText = "—";

    /// <summary>Текущая скорость загрузки («12.4 Mbps»); «—» до второго снимка монитора.</summary>
    public string DownloadSpeedText
    {
        get => _downloadSpeedText;
        private set => Set(ref _downloadSpeedText, value);
    }

    private string _uploadSpeedText = "—";

    public string UploadSpeedText
    {
        get => _uploadSpeedText;
        private set => Set(ref _uploadSpeedText, value);
    }

    private string? _lastError;

    public string? LastError
    {
        get => _lastError;
        private set => Set(ref _lastError, value);
    }

    /// <summary>Неошибка-уведомление (янтарная плашка): например, источник недоступен и показан кэш.</summary>
    private string? _notice;

    public string? Notice
    {
        get => _notice;
        private set
        {
            if (Set(ref _notice, value))
            {
                Raise(nameof(NoticeText));
            }
        }
    }

    /// <summary>
    /// Текст плашки, который действительно показывается. Пока страна без серверов или список
    /// не загрузился, причину уже объясняет блок состояния каталога: вторая надпись рядом —
    /// шум, а для страны, которой в источнике нет, «показан кэш» — неправда.
    /// </summary>
    public string? NoticeText => CatalogStatus == CatalogStatus.Ready ? Notice : null;

    private string _autoServerLabel = Strings.Get(Strings.Keys.AutoServer);

    public string AutoServerLabel => _autoServerLabel;

    public string HeaderCountry => Strings.Get(Strings.Keys.Country);
    public string HeaderServer => Strings.Get(Strings.Keys.Server);
    public string HeaderStatus => Strings.Get(Strings.Keys.Status);
    public string HeaderSession => Strings.Get(Strings.Keys.Uptime);
    public string HeaderTraffic => Strings.Get(Strings.Keys.Traffic);

    /// <summary>
    /// Инициализация: страны, восстановление выбора, автоподключение (§22.1). Без сохранённой
    /// страны (первый запуск) страна не выбирается тут: выбор сделает <see cref="TryAutoSelectCountry"/>,
    /// как только появятся первые доступные серверы.
    /// </summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        var settings = await _settingsService.LoadAsync(cancellationToken);
        Strings.SetLanguage(settings.Language);
        _onThemeChanged(settings.Theme);
        IsAutoSelect = settings.AutoServerSelection;

        var countries = await _catalog.GetCountriesAsync(cancellationToken);
        foreach (var country in countries)
        {
            Countries.Add(new CountryViewModel(country));
        }

        var saved = settings.LastCountryCode is { Length: > 0 } code ? Countries.FirstOrDefault(c => c.Code == code) : null;
        _countriesLoaded = true;
        if (saved is not null)
        {
            // установка без срабатывания смены: загрузим данные вручную ниже
            _selectedCountry = saved;
            Raise(nameof(SelectedCountry));
            await LoadCountryServersAsync(saved.Code, cancellationToken);
        }
        else
        {
            _awaitingCountrySelection = true;
            TryAutoSelectCountry(); // например, счётчики из кэша уже доставлены
            RaiseCatalogStatus();
        }

        if (settings.AutoConnectOnLaunch && !CanConnect)
        {
            _autoConnectWhenReady = true; // серверы ещё не проверены — подключиться, когда появятся
        }

        if (settings.AutoConnectOnLaunch && CanConnect)
        {
            await ConnectAsync();
        }
    }

    /// <summary>Смена страны: приоритет фонового обновления + загрузка списка.</summary>
    private async Task OnCountryChangedAsync(string countryCode)
    {
        LastError = null;
        Notice = null;
        await _onCountrySelected(countryCode);
        await LoadCountryServersAsync(countryCode);
        await PersistSelectionAsync(countryCode, SelectedServer?.Id);
    }

    private async Task LoadCountryServersAsync(string countryCode, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<VpnServer> servers;
        try
        {
            servers = await _catalog.GetServersAsync(countryCode, cancellationToken);
            Notice = null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is VpnException or HttpRequestException or TimeoutException)
        {
            // Не затираем последний успешный список временным отказом источника.
            servers = _serversByCountry.TryGetValue(countryCode, out var lastGood)
                ? lastGood
                : Array.Empty<VpnServer>();
            Notice = Strings.Get(Strings.Keys.SourceUnavailableHint);
        }

        _serversByCountry[countryCode] = [.. servers];
        RebuildServersList(countryCode);
        RefreshCountryCount(countryCode);
        RaiseCatalogStatus();
    }

    /// <summary>
    /// Фоновое обновление каталога/здоровья страны: пересчитать счётчик страны и,
    /// если страна открыта, обновить список на месте без сброса выбора (§7.6).
    /// Работает для любых стран, включая ещё не открывавшиеся — счётчики в списке
    /// стран заполняются автоматически, а не остаются нулями до первого клика.
    /// </summary>
    public void UpdateCountryServers(string countryCode, IReadOnlyList<VpnServer> servers)
    {
        _serversByCountry[countryCode] = [.. servers];
        RefreshCountryCount(countryCode);
        RebuildServersList(countryCode);
        TryAutoSelectCountry();
        RaiseCatalogStatus();
    }

    /// <summary>Автоподключение при запуске откладывается до первого доступного сервера (§22.1).</summary>
    private void TryPendingAutoConnect()
    {
        if (!_autoConnectWhenReady || !CanConnect)
        {
            return;
        }

        _autoConnectWhenReady = false;
        _ = ConnectAsync();
    }

    public void OnSnapshot(MonitorSnapshot snapshot)
    {
        TrafficText = snapshot.State == VpnLinkState.Down
            ? "—"
            : $"↓ {FormatBytes(snapshot.BytesDownloaded)} · ↑ {FormatBytes(snapshot.BytesUploaded)}";
        AppendSpeedSample(snapshot);
    }

    /// <summary>
    /// Скорость — разность счётчиков соседних снимков монитора; первый снимок даёт «—»,
    /// сброс счётчиков — ноль. Окно больше интервала мониторинга не принимается.
    /// </summary>
    private void AppendSpeedSample(MonitorSnapshot snapshot)
    {
        if (snapshot.State == VpnLinkState.Down
            || snapshot.BytesDownloaded is not { } downloaded
            || snapshot.BytesUploaded is not { } uploaded)
        {
            ResetSpeedSamples();
            return;
        }

        double? downloadSpeed = null;
        double? uploadSpeed = null;
        if (_lastSample is { } last && snapshot.CheckedAt > last.At)
        {
            var seconds = (snapshot.CheckedAt - last.At).TotalSeconds;
            if (seconds <= 60)
            {
                // Счётчики — в байтах, скорость — в битах в секунду.
                downloadSpeed = Math.Max(0, downloaded - last.Downloaded) * 8 / seconds;
                uploadSpeed = Math.Max(0, uploaded - last.Uploaded) * 8 / seconds;
            }
        }

        _lastSample = (snapshot.CheckedAt, downloaded, uploaded);
        DownloadSpeedText = FormatSpeed(downloadSpeed);
        UploadSpeedText = FormatSpeed(uploadSpeed);
        Traffic.Add(downloadSpeed, uploadSpeed);
    }

    private void ResetSpeedSamples()
    {
        _lastSample = null;
        DownloadSpeedText = "—";
        UploadSpeedText = "—";
        Traffic.Clear();
    }

    private void RebuildServersList(string countryCode)
    {
        if (!string.Equals(SelectedCountry?.Code, countryCode, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var servers = (_serversByCountry.TryGetValue(countryCode, out var list) ? list : [])
            .Where(s => s.IsAvailable)
            .OrderBy(s => s, ServerComparer)
            .ToList();

        var existingById = Servers.ToDictionary(s => s.Id, s => s);
        var keepIds = new HashSet<string>(servers.Select(s => s.Id), StringComparer.Ordinal);
        for (var i = Servers.Count - 1; i >= 0; i--)
        {
            if (!keepIds.Contains(Servers[i].Id))
            {
                if (SelectedServer?.Id == Servers[i].Id)
                {
                    SelectedServer = null; // сервер исчез — выбор не висит на недоступном (§7.6)
                }

                Servers.RemoveAt(i);
            }
        }

        for (var i = 0; i < servers.Count; i++)
        {
            var source = servers[i];
            if (existingById.TryGetValue(source.Id, out var row))
            {
                row.RefreshFrom(source);
                var currentIndex = IndexOfServer(source.Id);
                if (currentIndex >= 0 && currentIndex != i)
                {
                    Servers.Move(currentIndex, i);
                }
            }
            else
            {
                Servers.Insert(i, new ServerViewModel(source));
            }
        }

        RebuildQuickServers();
        Raise(nameof(CanConnect));
        RaiseCatalogStatus();
        TryPendingAutoConnect();
    }

    /// <summary>«Quick connect» — те же объекты-строки, что и в основном списке (обновляются на месте).</summary>
    private void RebuildQuickServers()
    {
        var top = Servers.Take(QuickServerCount).ToList();
        for (var i = QuickServers.Count - 1; i >= 0; i--)
        {
            if (!top.Contains(QuickServers[i]))
            {
                QuickServers.RemoveAt(i);
            }
        }

        for (var i = 0; i < top.Count; i++)
        {
            var currentIndex = QuickServers.IndexOf(top[i]);
            if (currentIndex < 0)
            {
                QuickServers.Insert(i, top[i]);
            }
            else if (currentIndex != i)
            {
                QuickServers.Move(currentIndex, i);
            }
        }
    }

    private Comparer<VpnServer> ServerComparer =>
        _selectedSort?.Mode switch
        {
            ServerSortMode.Name => Comparer<VpnServer>.Create(
                (a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.InvariantCulture)),
            ServerSortMode.LastCheck => Comparer<VpnServer>.Create((a, b) =>
            {
                var left = a.LastSuccessfulCheckAt ?? DateTimeOffset.MinValue;
                var right = b.LastSuccessfulCheckAt ?? DateTimeOffset.MinValue;
                return right.CompareTo(left); // свежие проверки первыми
            }),
            _ => Comparer<VpnServer>.Create((a, b) =>
            {
                var left = a.LatencyMs ?? int.MaxValue;
                var right = b.LatencyMs ?? int.MaxValue;
                return left != right ? left.CompareTo(right)
                    : string.Compare(a.DisplayName, b.DisplayName, StringComparison.InvariantCulture);
            }),
        };

    private int IndexOfServer(string id)
    {
        for (var i = 0; i < Servers.Count; i++)
        {
            if (Servers[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }

    private void RefreshCountryCount(string countryCode)
    {
        var count = _serversByCountry.TryGetValue(countryCode, out var list) ? list.Count(s => s.IsAvailable) : 0;
        if (Countries.FirstOrDefault(c => c.Code == countryCode) is { } country)
        {
            country.Refresh(count);
        }
    }

    /// <summary>Автоматический выбор (§8.2): минимальная достоверная задержка; гистерезис — не прыгать при ±10%.</summary>
    private VpnServer? PickAutomaticServer(HashSet<string> excluded)
    {
        var candidates = Servers.Where(s => s.Server.IsAvailable && !excluded.Contains(s.Id)).ToList();
        if (candidates.Count == 0)
        {
            return null;
        }

        var measured = candidates.Where(s => s.LatencyMs is not null).OrderBy(s => s.LatencyMs).ToList();
        if (measured.Count == 0)
        {
            return candidates[0].Server; // все Unknown — берём первого
        }

        if (_lastAutoServerId is { Length: > 0 } lastId
            && Servers.FirstOrDefault(s => s.Id == lastId) is { } current
            && current.Server.IsAvailable
            && !excluded.Contains(current.Id)
            && current.LatencyMs is int currentMs
            && measured[0].LatencyMs is int bestMs
            && bestMs >= currentMs * AutoSwitchImprovement)
        {
            return current.Server; // текущий всё ещё достаточно хорош
        }

        _lastAutoServerId = measured[0].Id;
        return measured[0].Server;
    }

    private async Task ConnectAsync()
    {
        if (Interlocked.Exchange(ref _connectInProgress, 1) != 0)
        {
            return;
        }

        Raise(nameof(CanConnect));
        CommandRequery.Request();
        try
        {
            const int autoAttempts = 3; // авто-режим перебирает кандидатов (§8.2), ручной — одна попытка
            var excluded = new HashSet<string>(StringComparer.Ordinal);
            VpnException? lastError = null;

            for (var attempt = 0; attempt < (IsAutoSelect ? autoAttempts : 1); attempt++)
            {
                var target = IsAutoSelect ? PickAutomaticServer(excluded) : SelectedServer?.Server;
                if (target is null)
                {
                    break;
                }

                try
                {
                    _requestedServer = target;
                    await _vpn.ConnectAsync(target);
                    LastError = null;
                    return;
                }
                catch (VpnException ex)
                {
                    lastError = ex;
                    excluded.Add(target.Id);
                    if (!ex.Error.IsRetryable)
                    {
                        break;
                    }
                }
                catch (Exception ex)
                {
                    lastError = new VpnException(new VpnError(
                        VpnErrorCode.UnexpectedError,
                        "Failed to establish VPN connection",
                        ex.Message,
                        isRetryable: false), ex);
                    break;
                }
            }

            LastError = lastError is null
                ? Strings.Get(Strings.Keys.NoServerError)
                : VpnClient.App.Localization.ErrorMessages.Localize(lastError.Error, Strings.Language);
        }
        finally
        {
            Interlocked.Exchange(ref _connectInProgress, 0);
            Raise(nameof(CanConnect));
            CommandRequery.Request();
        }
    }

    /// <summary>Отключение при выходе из приложения (§8.4) — без UI-исключений.</summary>
    public Task DisconnectSilentlyAsync() => DisconnectAsync();

    private async Task DisconnectAsync()
    {
        try
        {
            await _vpn.DisconnectAsync();
            LastError = null;
        }
        catch (VpnException ex)
        {
            LastError = VpnClient.App.Localization.ErrorMessages.Localize(ex.Error, Strings.Language);
        }
    }

    private async Task PersistSelectionAsync(string countryCode, string? serverId)
    {
        var settings = await _settingsService.LoadAsync();
        settings.LastCountryCode = countryCode;
        settings.LastServerId = serverId;
        await _settingsService.SaveAsync(settings);
    }

    private void OnStateChanged(object? sender, VpnConnectionState state)
    {
        _connectedSince = state == VpnConnectionState.Connected ? DateTimeOffset.UtcNow : _connectedSince;
        if (state is VpnConnectionState.Disconnected or VpnConnectionState.Error)
        {
            _connectedSince = null;
            UptimeText = "00:00:00";
            TrafficText = "—";
            ResetSpeedSamples();
        }

        if (state == VpnConnectionState.Connected)
        {
            var active = _vpn.CurrentServer ?? _requestedServer;
            ActiveServerId = active?.Id;
            ActiveServerName = active?.DisplayName;
        }
        else if (state is VpnConnectionState.Disconnected or VpnConnectionState.Error)
        {
            ActiveServerId = null;
            ActiveServerName = null;
        }

        Raise(nameof(ActiveServerId));
        Raise(nameof(ActiveServerName));
        Raise(nameof(State));
        Raise(nameof(StateText));
        Raise(nameof(MainButtonText));
        Raise(nameof(CanConnect));
        Raise(nameof(CanDisconnect));
        Raise(nameof(IsBusy));
        Raise(nameof(StatusKind));
        Raise(nameof(StatusCaption));
        Raise(nameof(SubtitleText));
        CommandRequery.Request(); // состояние меняется и из фонового потока: кнопки не должны ждать движения мыши
    }

    private void OnTick()
    {
        if (_connectedSince is { } since)
        {
            UptimeText = (DateTimeOffset.UtcNow - since).ToString(@"hh\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    private static IReadOnlyList<NavItem> BuildNavigation() =>
    [
        new(AppPage.Home, Strings.Get(Strings.Keys.NavHome)),
        new(AppPage.Servers, Strings.Get(Strings.Keys.NavServers)),
        new(AppPage.Settings, Strings.Get(Strings.Keys.Settings)),
    ];

    private void OnLanguageChanged()
    {
        _autoServerLabel = Strings.Get(Strings.Keys.AutoServer);
        RefreshSortOptions();
        Navigation = BuildNavigation();
        Raise(nameof(Navigation));
        Raise(nameof(CurrentNavigation));
        Raise(nameof(AutoServerLabel));
        Raise(nameof(StateText));
        Raise(nameof(MainButtonText));
        Raise(nameof(StatusCaption));
        Raise(nameof(HeaderCountry));
        Raise(nameof(HeaderServer));
        Raise(nameof(HeaderStatus));
        Raise(nameof(HeaderSession));
        Raise(nameof(HeaderTraffic));
        foreach (var country in Countries)
        {
            country.Refresh(country.ServersCount);
        }

        foreach (var server in Servers)
        {
            server.RefreshTexts();
        }

        // После стран: подсказка «Available now» и подпись поля страны зависят от языка
        RaiseCatalogStatus();
    }

    private static string FormatSpeed(double? bitsPerSecond) => bitsPerSecond switch
    {
        null => "—",
        < 1_000 => $"{bitsPerSecond:0} bps",
        < 1_000_000 => $"{bitsPerSecond / 1000:0.#} Kbps",
        _ => $"{bitsPerSecond / 1_000_000:0.#} Mbps",
    };

    private static string FormatBytes(long? bytes) => bytes switch
    {
        null or 0 => "0 B",
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024:0.#} MB",
        _ => $"{bytes / 1024.0 / 1024 / 1024:0.#} GB",
    };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _state.StateChanged -= OnStateChanged;
        Strings.LanguageChanged -= OnLanguageChanged;
        _uptimeSubscription.Dispose();
        ServersPage.Dispose();
        SettingsPage.Dispose();
    }
}
