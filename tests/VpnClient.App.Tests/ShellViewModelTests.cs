using System.Globalization;
using VpnClient.App.Localization;
using VpnClient.App.ViewModels;
using VpnClient.Core.Models;
using VpnClient.Vpn.Monitoring;

namespace VpnClient.App.Tests;

/// <summary>Оболочка (навигация, «Quick connect», семантика статуса, трафик) и страница серверов.</summary>
public sealed class ShellViewModelTests : ViewModelTestBase
{
    [Fact]
    public async Task Navigation_switches_pages()
    {
        await InitializeAsync();
        Assert.Equal(AppPage.Home, _viewModel.CurrentPage);
        Assert.Same(_viewModel, _viewModel.CurrentPageContent);
        Assert.Equal(AppPage.Home, Assert.Single(_viewModel.Navigation, n => n.Label == Strings.Get(Strings.Keys.NavHome)).Page);

        _viewModel.NavigateCommand.Execute(AppPage.Servers);
        Assert.Same(_viewModel.ServersPage, _viewModel.CurrentPageContent);
        Assert.Equal(AppPage.Servers, _viewModel.CurrentNavigation?.Page);

        // Меню рейла — двустороннее: выбор пункта переключает страницу.
        _viewModel.CurrentNavigation = _viewModel.Navigation.Single(n => n.Page == AppPage.Settings);
        Assert.Same(_viewModel.SettingsPage, _viewModel.CurrentPageContent);

        _viewModel.OpenSettingsCommand.Execute(null);
        Assert.Equal(AppPage.Settings, _viewModel.CurrentPage);
        await UntilAsync(() => _viewModel.SettingsPage.Sections.Count == 4);
    }

    [Fact]
    public async Task Quick_connect_shows_first_sorted_servers_and_updates_in_place()
    {
        _catalog.Countries["de"] =
        [
            TestServers.Make("slow", latencyMs: 200),
            TestServers.Make("fast", latencyMs: 30),
            TestServers.Make("mid", latencyMs: 80),
            TestServers.Make("dead", available: false),
            TestServers.Make("u1"),
            TestServers.Make("u2"),
        ];
        await InitializeAsync();

        Assert.Equal(["fast", "mid", "slow", "u1"], _viewModel.QuickServers.Select(s => s.Id).ToArray());
        Assert.All(_viewModel.QuickServers, quick => Assert.Contains(_viewModel.Servers, row => ReferenceEquals(row, quick)));

        // «slow» стал мгновенным — те же объекты-строки, порядок обновился на месте (§7.6).
        var fast = _viewModel.QuickServers[0];
        _catalog.Countries["de"] =
        [
            TestServers.Make("slow", latencyMs: 5),
            TestServers.Make("fast", latencyMs: 30),
            TestServers.Make("mid", latencyMs: 80),
            TestServers.Make("u1"),
        ];
        PushCatalog("de");

        Assert.Equal(["slow", "fast", "mid", "u1"], _viewModel.QuickServers.Select(s => s.Id).ToArray());
        Assert.Same(fast, _viewModel.QuickServers[1]);
    }

    [Fact]
    public async Task Picking_a_quick_server_switches_to_manual_mode_without_connecting()
    {
        _catalog.Countries["de"] = [TestServers.Make("a", latencyMs: 10), TestServers.Make("b", latencyMs: 20)];
        await InitializeAsync();
        Assert.True(_viewModel.IsAutoSelect);

        _viewModel.SelectServerCommand.Execute(_viewModel.QuickServers[1]);

        Assert.False(_viewModel.IsAutoSelect);
        Assert.Same(_viewModel.QuickServers[1], _viewModel.SelectedServer);
        Assert.True(_viewModel.QuickServers[1].IsPicked);
        Assert.False(_viewModel.QuickServers[0].IsPicked);
        Assert.Empty(_vpn.ConnectAttempts);
    }

    [Theory]
    [InlineData(VpnConnectionState.Disconnected, ConnectionStatusKind.Idle)]
    [InlineData(VpnConnectionState.Preparing, ConnectionStatusKind.Busy)]
    [InlineData(VpnConnectionState.Connecting, ConnectionStatusKind.Busy)]
    [InlineData(VpnConnectionState.Connected, ConnectionStatusKind.Protected)]
    [InlineData(VpnConnectionState.Reconnecting, ConnectionStatusKind.Busy)]
    [InlineData(VpnConnectionState.Disconnecting, ConnectionStatusKind.Stopping)]
    [InlineData(VpnConnectionState.Error, ConnectionStatusKind.Error)]
    public void Status_kind_follows_the_single_state_machine(VpnConnectionState state, ConnectionStatusKind expected)
    {
        _vpn.State.Force(state);

        Assert.Equal(expected, _viewModel.StatusKind);
    }

    [Fact]
    public async Task Power_button_label_names_the_state_while_busy()
    {
        await InitializeAsync();
        Assert.Equal(Strings.Get(Strings.Keys.Connect), _viewModel.MainButtonText);
        Assert.Equal(Strings.Get(Strings.Keys.NotProtected), _viewModel.StatusCaption);

        _vpn.State.Force(VpnConnectionState.Connecting);
        Assert.Equal(Strings.Get(Strings.Keys.Connecting), _viewModel.MainButtonText);
        Assert.Equal(Strings.Get(Strings.Keys.StatusConnecting), _viewModel.StatusCaption);

        _vpn.State.Force(VpnConnectionState.Connected);
        Assert.Equal(Strings.Get(Strings.Keys.Disconnect), _viewModel.MainButtonText);
        Assert.Equal(Strings.Get(Strings.Keys.Protected), _viewModel.StatusCaption);

        _vpn.State.Force(VpnConnectionState.Error);
        Assert.Equal(Strings.Get(Strings.Keys.Connect), _viewModel.MainButtonText);
        Assert.Equal(Strings.Get(Strings.Keys.ConnectionError), _viewModel.StatusCaption);
    }

    [Fact]
    public async Task Active_server_is_reported_while_connected()
    {
        _catalog.Countries["de"] = [TestServers.Make("a")];
        await InitializeAsync();
        Assert.Null(_viewModel.ActiveServerId);

        _viewModel.ConnectCommand.Execute(null);

        Assert.Equal("a", _viewModel.ActiveServerId);
        Assert.Equal("node-a", _viewModel.ActiveServerName);
        Assert.Equal(string.Format(CultureInfo.InvariantCulture, Strings.Get(Strings.Keys.ConnectedToFormat), "Germany · node-a"), _viewModel.SubtitleText);

        await _vpn.DisconnectAsync();

        Assert.Null(_viewModel.ActiveServerId);
        Assert.Equal(Strings.Get(Strings.Keys.RealIpVisible), _viewModel.SubtitleText);
    }

    [Fact]
    public async Task Speed_is_derived_from_consecutive_snapshots_in_bits_per_second()
    {
        await InitializeAsync();
        var start = DateTimeOffset.UtcNow;

        // Первый снимок — только счётчики, скорости ещё нет (в истории — «неизвестный» замер).
        _viewModel.OnSnapshot(new MonitorSnapshot(VpnLinkState.Healthy, start, BytesDownloaded: 10_000_000, BytesUploaded: 1_000_000, Uptime: null, Detail: null));
        Assert.Equal("—", _viewModel.DownloadSpeedText);
        Assert.Equal(1, _viewModel.Traffic.Count);

        _viewModel.OnSnapshot(new MonitorSnapshot(VpnLinkState.Healthy, start.AddSeconds(10), BytesDownloaded: 20_000_000, BytesUploaded: 3_000_000, Uptime: null, Detail: null));

        Assert.Equal(Mbps(8), _viewModel.DownloadSpeedText); // +10 МБ за 10 с = 8 Мбит/с
        Assert.Equal(Mbps(1.6), _viewModel.UploadSpeedText); // +2 МБ за 10 с
        Assert.Equal(2, _viewModel.Traffic.Count);

        // Потеря линии — счётчики недостоверны: скорость и история сбрасываются.
        _viewModel.OnSnapshot(new MonitorSnapshot(VpnLinkState.Down, start.AddSeconds(20), BytesDownloaded: 0, BytesUploaded: 0, Uptime: null, Detail: null));
        Assert.Equal("—", _viewModel.DownloadSpeedText);
        Assert.Equal("—", _viewModel.UploadSpeedText);
        Assert.Equal(0, _viewModel.Traffic.Count);
    }

    [Fact]
    public void Traffic_history_keeps_a_bounded_window_oldest_first()
    {
        var history = new TrafficHistory();
        for (var i = 0; i < TrafficHistory.Capacity + 25; i++)
        {
            history.Add(i, null);
        }

        var download = new double?[TrafficHistory.Capacity];
        var upload = new double?[TrafficHistory.Capacity];
        history.CopyTo(download, upload);

        Assert.Equal(TrafficHistory.Capacity, history.Count);
        Assert.Equal(25.0, download[0]);
        Assert.Equal(TrafficHistory.Capacity + 24.0, download[^1]);
        Assert.All(upload, value => Assert.Null(value));

        history.Clear();
        Assert.Equal(0, history.Count);
    }

    [Fact]
    public async Task Servers_page_search_filters_rows_without_losing_selection()
    {
        _catalog.Countries["de"] =
        [
            TestServers.Make("alpha", latencyMs: 10),
            TestServers.Make("beta", latencyMs: 20),
            TestServers.Make("gamma", latencyMs: 30),
        ];
        await InitializeAsync();
        var page = _viewModel.ServersPage;
        _viewModel.SelectedServer = _viewModel.Servers[0];
        Assert.False(page.ShowNoMatches);

        page.SearchText = "ALP"; // без учёта регистра
        Assert.Equal(["alpha"], page.Servers.Cast<ServerViewModel>().Select(s => s.Id).ToArray());

        // Выбранная строка отфильтрована — выбор не потерян (сброс выбора только из Owner).
        page.SearchText = "bet";
        Assert.Equal(["beta"], page.Servers.Cast<ServerViewModel>().Select(s => s.Id).ToArray());
        Assert.Equal("alpha", _viewModel.SelectedServer?.Id);

        page.SearchText = "zzz";
        Assert.True(page.Servers.IsEmpty);
        Assert.True(page.ShowNoMatches);

        page.SearchText = string.Empty;
        Assert.Equal(3, page.Servers.Cast<ServerViewModel>().Count());
        Assert.False(page.ShowNoMatches);
    }

    [Fact]
    public async Task Servers_page_connects_to_the_chosen_row()
    {
        _catalog.Countries["de"] = [TestServers.Make("a", latencyMs: 10), TestServers.Make("b", latencyMs: 20)];
        await InitializeAsync();
        var page = _viewModel.ServersPage;

        page.ConnectSelectedCommand.Execute(_viewModel.Servers[1]);

        Assert.Equal(["b"], _vpn.ConnectedWith.Select(s => s.Id).ToArray());
        Assert.False(_viewModel.IsAutoSelect);
        Assert.Equal("b", _viewModel.SelectedServer?.Id);
        Assert.True(page.IsConnectedToSelected);
        Assert.False(page.NeedsDisconnectFirst);
        Assert.False(page.ConnectSelectedCommand.CanExecute(_viewModel.Servers[1])); // уже подключены к этой строке

        // Другая строка при активном подключении: переключение не предусмотрено — сначала отключиться.
        _viewModel.SelectedServer = _viewModel.Servers[0];
        Assert.True(page.NeedsDisconnectFirst);
        Assert.False(page.ConnectSelectedCommand.CanExecute(_viewModel.Servers[0]));

        await _vpn.DisconnectAsync();
        Assert.False(page.NeedsDisconnectFirst);
        Assert.True(page.ConnectSelectedCommand.CanExecute(_viewModel.Servers[0]));
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(24, 4)]
    [InlineData(60, 4)]
    [InlineData(61, 3)]
    [InlineData(120, 3)]
    [InlineData(121, 2)]
    [InlineData(200, 2)]
    [InlineData(201, 1)]
    public void Latency_level_buckets(int? latencyMs, int level)
        => Assert.Equal(level, ServerViewModel.LatencyLevelOf(latencyMs));

    [Fact]
    public void Latency_quality_fills_the_ring_and_text_names_the_level()
    {
        Assert.Equal(0, ServerViewModel.LatencyQualityOf(null));
        Assert.Equal(1.0, ServerViewModel.LatencyQualityOf(30));
        Assert.Equal(0.08, ServerViewModel.LatencyQualityOf(500));

        var row = new ServerViewModel(TestServers.Make("x", latencyMs: 90));
        Assert.Equal(ServerViewModel.LatencyQualityOf(90), row.LatencyQuality);
        Assert.Equal(Strings.Get(Strings.Keys.LatencyFair), row.LatencyQualityText);
        Assert.Equal("90 ms", row.LatencyText);

        row.RefreshFrom(TestServers.Make("x"));

        Assert.Equal("—", row.LatencyText);
        Assert.Equal(Strings.Get(Strings.Keys.LatencyUnknown), row.LatencyQualityText);
    }

    [Fact]
    public void Country_row_text_reports_available_server_count()
    {
        var country = new CountryViewModel(new CountryInfo { Code = "de", Name = "Germany", FlagCode = "de" });
        country.Refresh(12);

        Assert.Equal(12, country.ServersCount);
        Assert.Equal($"12 {Strings.Get(Strings.Keys.ServersSuffix)}", country.ServersText);
    }

    private static string Mbps(double value) => string.Format(CultureInfo.CurrentCulture, "{0:0.#} Mbps", value);
}
