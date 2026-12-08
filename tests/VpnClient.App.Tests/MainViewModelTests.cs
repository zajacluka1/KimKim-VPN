using VpnClient.App.ViewModels;
using VpnClient.App.Localization;
using VpnClient.Core.Models;
using VpnClient.Vpn.Monitoring;

namespace VpnClient.App.Tests;

public class MainViewModelTests : ViewModelTestBase
{
    [Fact]
    public async Task Initialize_loads_countries_and_available_servers_sorted_by_latency()
    {
        _catalog.Countries["de"] =
        [
            TestServers.Make("slow", latencyMs: 200),
            TestServers.Make("fast", latencyMs: 30),
            TestServers.Make("dead", available: false),
            TestServers.Make("unknown"), // Unknown: доступен, задержка не измерена
        ];

        await InitializeAsync();

        Assert.Equal(2, _viewModel.Countries.Count);
        Assert.NotNull(_viewModel.SelectedCountry);
        Assert.Equal("de", _viewModel.SelectedCountry.Code);

        // Недоступный скрыт; измеренные по возрастанию; Unknown с «—» после измеренных.
        Assert.Equal(["fast", "slow", "unknown"], _viewModel.Servers.Select(s => s.Id).ToArray());
        Assert.Equal("—", _viewModel.Servers[2].LatencyText);
        Assert.Equal("30 ms", _viewModel.Servers[0].LatencyText);
    }

    [Fact]
    public async Task Automatic_mode_connects_to_lowest_latency()
    {
        _catalog.Countries["de"] =
        [
            TestServers.Make("a", latencyMs: 120),
            TestServers.Make("b", latencyMs: 25),
        ];
        await InitializeAsync();
        _viewModel.IsAutoSelect = true;

        _viewModel.ConnectCommand.Execute(null);

        var connected = Assert.Single(_vpn.ConnectedWith);
        Assert.Equal("b", connected.Id);
    }

    [Fact]
    public async Task Hysteresis_keeps_current_auto_server_when_new_one_is_marginal()
    {
        // Первый выбор — единственный сервер.
        _catalog.Countries["de"] = [TestServers.Make("current", latencyMs: 100)];
        await InitializeAsync();
        _viewModel.IsAutoSelect = true;
        _viewModel.ConnectCommand.Execute(null);
        Assert.Equal("current", _vpn.ConnectedWith[0].Id);
        await _vpn.DisconnectAsync();

        // Появился чуть более быстрый (5% < порога 10%) — не переключаемся.
        _catalog.Countries["de"] =
        [
            TestServers.Make("current", latencyMs: 100),
            TestServers.Make("better", latencyMs: 95),
        ];
        PushCatalog("de");
        await UntilAsync(() => _viewModel.Servers.Any(s => s.Id == "better"));

        _viewModel.ConnectCommand.Execute(null);
        Assert.Equal("current", _vpn.ConnectedWith[1].Id);
        await _vpn.DisconnectAsync();

        // Существенно лучше (50%) — переключаемся.
        _catalog.Countries["de"] =
        [
            TestServers.Make("current", latencyMs: 100),
            TestServers.Make("much-better", latencyMs: 50),
        ];
        PushCatalog("de");
        await UntilAsync(() => _viewModel.Servers.Any(s => s.Id == "much-better"));

        _viewModel.ConnectCommand.Execute(null);
        Assert.Equal("much-better", _vpn.ConnectedWith[2].Id);
    }

    [Fact]
    public async Task Manual_selection_ignores_automatic_picker()
    {
        _catalog.Countries["de"] =
        [
            TestServers.Make("a", latencyMs: 120),
            TestServers.Make("b", latencyMs: 25),
        ];
        await InitializeAsync();
        _viewModel.IsAutoSelect = false;
        _viewModel.SelectedServer = _viewModel.Servers.First(s => s.Id == "a");

        _viewModel.ConnectCommand.Execute(null);

        Assert.Equal("a", _vpn.ConnectedWith.Single().Id);
    }

    [Fact]
    public async Task Connect_failure_surfaces_localized_user_message()
    {
        _catalog.Countries["de"] = [TestServers.Make("only", latencyMs: 10)];
        await InitializeAsync();
        _vpn.State.Force(VpnConnectionState.Error);
        _viewModel.IsAutoSelect = true;
        _viewModel.ConnectCommand.Execute(null);
        await UntilAsync(() => _vpn.ConnectedWith.Count > 0);
        await _vpn.DisconnectAsync();

        Assert.Null(_viewModel.LastError);
        Assert.Equal(Strings.Get(Strings.Keys.Disconnected), _viewModel.StateText);
    }

    [Fact]
    public async Task Catalog_update_updates_rows_in_place_without_losing_selection()
    {
        _catalog.Countries["de"] =
        [
            TestServers.Make("a", latencyMs: 100),
            TestServers.Make("b", latencyMs: 50),
        ];
        await InitializeAsync();
        _viewModel.IsAutoSelect = false;
        _viewModel.SelectedServer = _viewModel.Servers.First(s => s.Id == "a");
        var rowA = _viewModel.Servers.First(s => s.Id == "a");

        // «a» ускорился, «b» умер.
        _catalog.Countries["de"] =
        [
            TestServers.Make("a", latencyMs: 20),
            TestServers.Make("b", available: false),
        ];
        PushCatalog("de");
        await UntilAsync(() => _viewModel.Servers.All(s => s.Id != "b"));

        Assert.Equal("a", _viewModel.SelectedServer?.Id); // выбор сохранён
        Assert.Same(rowA, _viewModel.Servers.Single()); // строка не пересоздана
        Assert.Equal("20 ms", rowA.LatencyText); // обновлена на месте
    }

    [Fact]
    public async Task Rapid_connect_clicks_start_only_one_connection_attempt()
    {
        _catalog.Countries["de"] = [TestServers.Make("only", latencyMs: 10)];
        await InitializeAsync();
        _vpn.ConnectDelay = TimeSpan.FromMilliseconds(200);

        _viewModel.ConnectCommand.Execute(null);
        _viewModel.ConnectCommand.Execute(null);

        await UntilAsync(() => _vpn.ConnectedWith.Count == 1);
        Assert.Single(_vpn.ConnectAttempts);
    }

    [Fact]
    public async Task Country_source_failure_keeps_last_successful_server_list()
    {
        _catalog.Countries["de"] = [TestServers.Make("de-node", latencyMs: 10)];
        await InitializeAsync();

        var cachedUsServers = new[] { TestServers.Make("us-cached", countryCode: "us", latencyMs: 20) };
        _viewModel.UpdateCountryServers("us", cachedUsServers);
        _catalog.FailingCountries.Add("us");

        _viewModel.SelectedCountry = _viewModel.Countries.Single(country => country.Code == "us");
        await UntilAsync(() => _viewModel.Servers.Any(server => server.Id == "us-cached"));

        Assert.Single(_viewModel.Servers);
        Assert.Equal("us-cached", _viewModel.Servers[0].Id);
        Assert.NotNull(_viewModel.Notice);
    }

    [Fact]
    public async Task Snapshot_updates_traffic_text()
    {
        await InitializeAsync();

        _viewModel.OnSnapshot(new MonitorSnapshot(
            VpnLinkState.Healthy, DateTimeOffset.UtcNow, BytesDownloaded: 2_000_000, BytesUploaded: 500, Uptime: null, Detail: null));

        Assert.Contains("MB", _viewModel.TrafficText, StringComparison.Ordinal);
        Assert.Contains("500 B", _viewModel.TrafficText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Uptime_ticker_updates_text_while_connected()
    {
        _catalog.Countries["de"] = [TestServers.Make("a", latencyMs: 10)];
        await InitializeAsync();
        _viewModel.IsAutoSelect = true;
        _viewModel.ConnectCommand.Execute(null);

        _ticker.Tick();

        Assert.Matches(@"^\d{2}:\d{2}:\d{2}$", _viewModel.UptimeText);
    }

    [Fact]
    public async Task Changing_country_notifies_priority_and_persists_selection()
    {
        _catalog.Countries["de"] = [TestServers.Make("a")];
        _catalog.Countries["us"] = [TestServers.Make("u1", countryCode: "us")];
        await InitializeAsync();

        _viewModel.SelectedCountry = _viewModel.Countries.First(c => c.Code == "us");
        await UntilAsync(() => _viewModel.Servers.Count == 1);

        Assert.Contains("us", _selectedNotifications);
        Assert.Equal("us", _viewModel.Servers.Single().Server.CountryCode);
    }

    [Fact]
    public async Task CanConnect_requires_target_and_manual_mode_requires_selection()
    {
        _catalog.Countries["de"] = [TestServers.Make("a", latencyMs: 10)];
        await InitializeAsync();

        // Авто-режим: цель есть, пока есть доступные серверы.
        Assert.True(_viewModel.CanConnect);

        // Все серверы исчезли — кнопка недоступна (§7.6).
        _catalog.Countries["de"] = [];
        PushCatalog("de");
        await UntilAsync(() => _viewModel.Servers.Count == 0);
        Assert.False(_viewModel.CanConnect);

        // Ручной режим без выбора — тоже недоступна.
        _catalog.Countries["de"] = [TestServers.Make("a", latencyMs: 10)];
        PushCatalog("de");
        await UntilAsync(() => _viewModel.Servers.Count == 1);
        _viewModel.IsAutoSelect = false;
        Assert.False(_viewModel.CanConnect);

        _viewModel.SelectedServer = _viewModel.Servers[0];
        Assert.True(_viewModel.CanConnect);
    }

    [Fact]
    public async Task Sort_modes_reorder_servers()
    {
        var morning = DateTimeOffset.UtcNow.AddMinutes(-10);
        var justNow = DateTimeOffset.UtcNow;
        _catalog.Countries["de"] =
        [
            TestServers.Make("zeta", latencyMs: 10),
            TestServers.Make("alpha", latencyMs: 200),
        ];
        _catalog.Countries["de"][1].LastSuccessfulCheckAt = justNow; // alpha проверялся только что
        _catalog.Countries["de"][0].LastSuccessfulCheckAt = morning;
        await InitializeAsync();

        // По умолчанию — по задержке.
        Assert.Equal(["zeta", "alpha"], _viewModel.Servers.Select(s => s.Id).ToArray());

        // По имени.
        _viewModel.SelectedSort = _viewModel.SortOptions.First(o => o.Mode == MainViewModel.ServerSortMode.Name);
        Assert.Equal(["alpha", "zeta"], _viewModel.Servers.Select(s => s.Id).ToArray());

        // По последней успешной проверке (свежие первыми).
        _viewModel.SelectedSort = _viewModel.SortOptions.First(o => o.Mode == MainViewModel.ServerSortMode.LastCheck);
        Assert.Equal(["alpha", "zeta"], _viewModel.Servers.Select(s => s.Id).ToArray());
    }

    [Fact]
    public async Task Background_update_refreshes_counter_of_unopened_country()
    {
        // Пользователь открыл DE; фоновый сервис обновил AU — счётчик в списке стран
        // должен обновиться без открытия AU (VM-инцидент: «AU: 0» при проверенных серверах).
        _catalog.Countries["de"] = [TestServers.Make("a", latencyMs: 10)];
        await InitializeAsync();
        Assert.Equal("de", _viewModel.SelectedCountry?.Code);

        _catalog.Countries["us"] =
        [
            TestServers.Make("us1", countryCode: "us", latencyMs: 20),
            TestServers.Make("us2", countryCode: "us", latencyMs: 30),
            TestServers.Make("dead", countryCode: "us", available: false),
        ];
        _viewModel.UpdateCountryServers("us", _catalog.Countries["us"]);

        var unitedStates = _viewModel.Countries.First(c => c.Code == "us");
        Assert.Equal(2, unitedStates.ServersCount); // только доступные
        Assert.Contains("2", unitedStates.DisplayText, StringComparison.Ordinal);

        // Список серверов US в UI не подгружен (страна не открыта).
        Assert.Equal("de", _viewModel.SelectedCountry?.Code);
        Assert.DoesNotContain(_viewModel.Servers, s => s.Server.CountryCode == "us");
    }
}
