using System.Globalization;
using VpnClient.App.Localization;
using VpnClient.App.ViewModels;
using VpnClient.Core.Settings;
using VpnClient.Infrastructure.ServerCatalog;
using VpnClient.Infrastructure.Storage;

namespace VpnClient.App.Tests;

/// <summary>
/// Первый запуск и состояния каталога: страна выбирается по первым результатам проверок,
/// а не по алфавиту; сохранённый выбор не трогается; «проверяем», «в стране нет серверов»
/// и «список не загрузился» различаются.
/// </summary>
public sealed class FirstRunTests : ViewModelTestBase
{
    [Fact]
    public async Task First_launch_waits_for_results_instead_of_picking_a_country_alphabetically()
    {
        await _viewModel.InitializeAsync();

        Assert.Null(_viewModel.SelectedCountry);
        Assert.Equal(CatalogStatus.Checking, _viewModel.CatalogStatus);
        Assert.True(_viewModel.IsCatalogChecking);
        Assert.False(_viewModel.CanConnect);
        Assert.Equal(Strings.Get(Strings.Keys.CheckingServers), _viewModel.SubtitleText);
        Assert.Equal(Strings.Get(Strings.Keys.CheckingServers), _viewModel.ServersPageSubtitle);
    }

    [Fact]
    public async Task First_launch_selects_a_country_as_soon_as_available_servers_appear_and_saves_the_choice()
    {
        await _viewModel.InitializeAsync();
        _catalog.Countries["de"] = [TestServers.Make("a", latencyMs: 30), TestServers.Make("dead", available: false)];

        PushCatalog("de");

        Assert.Equal("de", _viewModel.SelectedCountry?.Code);
        Assert.Equal(["a"], _viewModel.Servers.Select(s => s.Id).ToArray());
        Assert.Equal(CatalogStatus.Ready, _viewModel.CatalogStatus);
        Assert.False(_viewModel.IsCatalogChecking);
        Assert.True(_viewModel.CanConnect);
        Assert.Contains("de", _selectedNotifications); // страна стала приоритетом фоновой службы
        var saved = await new JsonSettingsService(_settingsPath).LoadAsync();
        Assert.Equal("de", saved.LastCountryCode); // на следующем запуске выбор восстановится
        Assert.Equal(Strings.Get(Strings.Keys.RealIpVisible), _viewModel.SubtitleText);
    }

    [Fact]
    public async Task With_cached_results_first_launch_picks_the_country_with_the_fastest_server()
    {
        _catalog.Countries["us"] = [TestServers.Make("u1", countryCode: "us", latencyMs: 20)];
        _catalog.Countries["de"] = [TestServers.Make("d1", latencyMs: 75)];
        PushCatalog("us"); // счётчики из кэша доставлены раньше конца инициализации
        PushCatalog("de");

        await _viewModel.InitializeAsync();

        Assert.Equal("us", _viewModel.SelectedCountry?.Code);
        Assert.Equal(CatalogStatus.Ready, _viewModel.CatalogStatus);
    }

    [Fact]
    public async Task Selection_is_made_once_and_is_not_revisited_when_a_faster_country_appears()
    {
        await _viewModel.InitializeAsync();
        _catalog.Countries["de"] = [TestServers.Make("d1", latencyMs: 80)];
        PushCatalog("de");
        _catalog.Countries["us"] = [TestServers.Make("u1", countryCode: "us", latencyMs: 10)];
        PushCatalog("us");

        Assert.Equal("de", _viewModel.SelectedCountry?.Code);
    }

    [Fact]
    public async Task Saved_country_is_restored_and_never_replaced_even_when_another_is_faster()
    {
        await new JsonSettingsService(_settingsPath).SaveAsync(new AppSettings { LastCountryCode = "us" });
        _catalog.Countries["us"] = [TestServers.Make("u1", countryCode: "us", latencyMs: 200)];
        _catalog.Countries["de"] = [TestServers.Make("d1", latencyMs: 5)];
        PushCatalog("us");
        PushCatalog("de");

        await _viewModel.InitializeAsync();

        Assert.Equal("us", _viewModel.SelectedCountry?.Code);
        Assert.Equal(CatalogStatus.Ready, _viewModel.CatalogStatus);
    }

    [Fact]
    public async Task Saved_country_without_servers_keeps_the_choice_and_explains_where_to_go()
    {
        await new JsonSettingsService(_settingsPath).SaveAsync(new AppSettings { LastCountryCode = "us" });
        _catalog.Countries["us"] = [];
        _catalog.Countries["de"] = [TestServers.Make("d1", latencyMs: 40), TestServers.Make("d2", latencyMs: 60)];
        PushCatalog("us");
        PushCatalog("de");

        await _viewModel.InitializeAsync();

        // Список получен, но проверки ещё не закончены — «проверяем», а не «нет серверов».
        Assert.Equal("us", _viewModel.SelectedCountry?.Code);
        Assert.Equal(CatalogStatus.Checking, _viewModel.CatalogStatus);
        Assert.Equal(Strings.Get(Strings.Keys.CheckingServers), _viewModel.SubtitleText);

        _viewModel.OnCountryCheckCompleted(new CountryCheckResult("us", 0, 0, RefreshFailed: false));

        Assert.Equal(CatalogStatus.EmptyCountry, _viewModel.CatalogStatus);
        Assert.True(_viewModel.IsCountryEmpty);
        Assert.Equal("us", _viewModel.SelectedCountry?.Code); // не переключили молча
        Assert.Equal(Format(Strings.Keys.NoServersInCountryFormat, "United States"), _viewModel.SubtitleText);
        Assert.Equal(Format(Strings.Keys.AvailableNowFormat, "Germany · 2"), _viewModel.AvailableCountriesText); // страны, где серверы есть
        Assert.Equal(Format(Strings.Keys.AvailableNowFormat, "Germany · 2"), _viewModel.EmptyCountryHint);
        Assert.False(_viewModel.CanRetryCatalog); // есть куда перейти — повторять нечего
        Assert.False(_viewModel.CanConnect);
        Assert.True(_viewModel.ChooseCountryCommand.CanExecute(null));
        Assert.False(_viewModel.RetryCatalogCommand.CanExecute(null));

        var opened = 0;
        _viewModel.OpenCountryPickerRequested += (_, _) => opened++;
        _viewModel.ChooseCountryCommand.Execute(null);
        Assert.Equal(1, opened);
    }

    [Fact]
    public async Task Empty_country_without_other_options_says_that_other_countries_are_still_being_checked()
    {
        await new JsonSettingsService(_settingsPath).SaveAsync(new AppSettings { LastCountryCode = "us" });
        PushCatalog("us");
        await _viewModel.InitializeAsync();
        _viewModel.OnCountryCheckCompleted(new CountryCheckResult("us", 0, 0, RefreshFailed: false));

        Assert.Equal(CatalogStatus.EmptyCountry, _viewModel.CatalogStatus);
        Assert.Null(_viewModel.AvailableCountriesText);
        Assert.Equal(Strings.Get(Strings.Keys.StillCheckingOthers), _viewModel.EmptyCountryHint);
        Assert.False(_viewModel.CanRetryCatalog); // остальные страны ещё проверяются
    }

    [Fact]
    public async Task User_choice_during_first_launch_wins_over_auto_selection()
    {
        await _viewModel.InitializeAsync();
        _viewModel.SelectedCountry = _viewModel.Countries.First(c => c.Code == "us");

        _catalog.Countries["de"] = [TestServers.Make("d1", latencyMs: 30)];
        PushCatalog("de");

        Assert.Equal("us", _viewModel.SelectedCountry?.Code);
        Assert.Equal(CatalogStatus.Checking, _viewModel.CatalogStatus);

        _viewModel.OnCountryCheckCompleted(new CountryCheckResult("us", 0, 0, RefreshFailed: false));

        Assert.Equal(CatalogStatus.EmptyCountry, _viewModel.CatalogStatus);
    }

    [Fact]
    public async Task Unavailable_source_is_reported_and_retry_recovers()
    {
        await _viewModel.InitializeAsync();
        ReportFailed("de", "nl", "us", "gb");

        Assert.Equal(CatalogStatus.Failed, _viewModel.CatalogStatus);
        Assert.True(_viewModel.IsCatalogFailed);
        Assert.Equal(Strings.Get(Strings.Keys.CatalogFailed), _viewModel.SubtitleText);
        Assert.Equal(Strings.Get(Strings.Keys.CatalogFailed), _viewModel.ServersPageSubtitle);
        Assert.True(_viewModel.RetryCatalogCommand.CanExecute(null));

        _viewModel.RetryCatalogCommand.Execute(null);
        await UntilAsync(() => _refreshRequests.Count == 1);

        Assert.Equal(CatalogStatus.Checking, _viewModel.CatalogStatus); // снова «проверяем», пока идёт проход
        Assert.False(_viewModel.RetryCatalogCommand.CanExecute(null));

        _catalog.Countries["de"] = [TestServers.Make("d1", latencyMs: 35)];
        PushCatalog("de");

        Assert.Equal("de", _viewModel.SelectedCountry?.Code);
        Assert.Equal(CatalogStatus.Ready, _viewModel.CatalogStatus);
    }

    [Fact]
    public async Task A_single_failed_country_does_not_mean_the_source_is_down()
    {
        await _viewModel.InitializeAsync();
        ReportFailed("de");

        Assert.Equal(CatalogStatus.Checking, _viewModel.CatalogStatus);
        Assert.False(_viewModel.RetryCatalogCommand.CanExecute(null));
    }

    [Fact]
    public async Task Failed_countries_next_to_loaded_servers_are_not_a_total_failure()
    {
        _catalog.Countries["de"] = [TestServers.Make("a", latencyMs: 10)];
        await InitializeAsync();

        ReportFailed("nl", "us", "gb", "fr");

        Assert.Equal(CatalogStatus.Ready, _viewModel.CatalogStatus);
        Assert.True(_viewModel.CanConnect);
    }

    [Fact]
    public async Task Failed_source_state_clears_when_the_source_recovers()
    {
        // В справочнике теста две страны: «источник недоступен» — когда не загрузились обе.
        await _viewModel.InitializeAsync();
        ReportFailed("de", "us");
        Assert.Equal(CatalogStatus.Failed, _viewModel.CatalogStatus);

        // Служба обновления сначала объявляет итог прохода, список с результатами приходит следом.
        _viewModel.OnCountryCheckCompleted(new CountryCheckResult("de", 1, 1, RefreshFailed: false));
        Assert.Equal(CatalogStatus.Checking, _viewModel.CatalogStatus); // результаты есть, список ещё в пути

        _catalog.Countries["de"] = [TestServers.Make("a", latencyMs: 10)];
        PushCatalog("de");

        Assert.Equal(CatalogStatus.Ready, _viewModel.CatalogStatus);
    }

    [Fact]
    public async Task Selected_country_that_loses_all_servers_becomes_empty_and_recovers_when_they_return()
    {
        _catalog.Countries["de"] = [TestServers.Make("a", latencyMs: 10)];
        await InitializeAsync();
        Assert.Equal(CatalogStatus.Ready, _viewModel.CatalogStatus);

        // Все серверы страны перестали отвечать: итог прохода приходит раньше списка.
        _viewModel.OnCountryCheckCompleted(new CountryCheckResult("de", 1, 0, RefreshFailed: false));
        Assert.Equal(CatalogStatus.EmptyCountry, _viewModel.CatalogStatus);
        _catalog.Countries["de"] = [TestServers.Make("a", available: false)];
        PushCatalog("de");
        Assert.Equal(CatalogStatus.EmptyCountry, _viewModel.CatalogStatus);

        _viewModel.OnCountryCheckCompleted(new CountryCheckResult("de", 1, 1, RefreshFailed: false));
        _catalog.Countries["de"] = [TestServers.Make("a", latencyMs: 12)];
        PushCatalog("de");
        Assert.Equal(CatalogStatus.Ready, _viewModel.CatalogStatus);
    }

    [Fact]
    public async Task Checking_ends_in_a_clear_state_when_every_country_reported_and_nothing_is_available()
    {
        await _viewModel.InitializeAsync();

        foreach (var country in _viewModel.Countries)
        {
            _viewModel.OnCountryCheckCompleted(new CountryCheckResult(country.Code, 2, 0, RefreshFailed: false));
        }

        Assert.Equal(CatalogStatus.NoServers, _viewModel.CatalogStatus);
        Assert.True(_viewModel.IsCatalogEmpty);
        Assert.Null(_viewModel.SelectedCountry);
        Assert.Equal(Strings.Get(Strings.Keys.NoServers), _viewModel.SubtitleText);
        Assert.True(_viewModel.RetryCatalogCommand.CanExecute(null));

        _viewModel.RetryCatalogCommand.Execute(null);
        await UntilAsync(() => _refreshRequests.Count == 1);

        Assert.Equal(CatalogStatus.Checking, _viewModel.CatalogStatus); // снова «проверяем», пока идёт проход
    }

    [Fact]
    public async Task Location_field_does_not_promise_a_choice_after_a_failure_or_when_nothing_is_available()
    {
        await _viewModel.InitializeAsync();
        Assert.Equal(Strings.Get(Strings.Keys.PickingLocation), _viewModel.LocationPlaceholder);

        ReportFailed("de", "us");
        Assert.Equal(Strings.Get(Strings.Keys.LocationUnavailable), _viewModel.LocationPlaceholder);

        _viewModel.RetryCatalogCommand.Execute(null);
        await UntilAsync(() => _refreshRequests.Count == 1);
        Assert.Equal(Strings.Get(Strings.Keys.PickingLocation), _viewModel.LocationPlaceholder);

        foreach (var country in _viewModel.Countries)
        {
            _viewModel.OnCountryCheckCompleted(new CountryCheckResult(country.Code, 2, 0, RefreshFailed: false));
        }

        Assert.Equal(CatalogStatus.NoServers, _viewModel.CatalogStatus);
        Assert.Equal(Strings.Get(Strings.Keys.NoServers), _viewModel.LocationPlaceholder);
    }

    [Fact]
    public async Task Country_missing_from_the_source_is_explained_by_one_message_not_two()
    {
        _catalog.FailingCountries.Add("de"); // как Армения в реальном источнике: списка нет и не было
        await new JsonSettingsService(_settingsPath).SaveAsync(new AppSettings { LastCountryCode = "de" });
        await _viewModel.InitializeAsync();

        Assert.NotNull(_viewModel.Notice); // причина зафиксирована
        Assert.Null(_viewModel.NoticeText); // но её уже объясняет блок состояния
        Assert.Equal(CatalogStatus.Checking, _viewModel.CatalogStatus);

        _viewModel.OnCountryCheckCompleted(new CountryCheckResult("de", 0, 0, RefreshFailed: true));
        Assert.Equal(CatalogStatus.EmptyCountry, _viewModel.CatalogStatus);
        Assert.Null(_viewModel.NoticeText);

        // Серверы появились из фонового прохода, а списочное обновление страны не удалось:
        // показан кэш при работающих серверах — здесь плашка говорит правду.
        _catalog.Countries["de"] = [TestServers.Make("a", latencyMs: 10)];
        PushCatalog("de");
        _viewModel.OnCountryCheckCompleted(new CountryCheckResult("de", 1, 1, RefreshFailed: false));

        Assert.Equal(CatalogStatus.Ready, _viewModel.CatalogStatus);
        Assert.Equal(_viewModel.Notice, _viewModel.NoticeText);
    }

    [Fact]
    public async Task Available_countries_hint_changes_language_together_with_the_country_list()
    {
        _catalog.Countries["us"] = [TestServers.Make("a", latencyMs: 10)];
        await new JsonSettingsService(_settingsPath).SaveAsync(new AppSettings { LastCountryCode = "de" });
        await _viewModel.InitializeAsync();
        _viewModel.OnCountryCheckCompleted(new CountryCheckResult("de", 0, 0, RefreshFailed: false));
        PushCatalog("us");
        _viewModel.OnCountryCheckCompleted(new CountryCheckResult("us", 1, 1, RefreshFailed: false));
        Assert.Equal(Format(Strings.Keys.AvailableNowFormat, "United States · 1"), _viewModel.AvailableCountriesText);

        // Значение на момент уведомления: привязка в интерфейсе перечитывает свойство именно тогда.
        string? notified = null;
        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainViewModel.AvailableCountriesText))
            {
                notified = _viewModel.AvailableCountriesText;
            }
        };

        Strings.SetLanguage("es");
        try
        {
            Assert.Equal(Format(Strings.Keys.AvailableNowFormat, "Estados Unidos · 1"), notified);
        }
        finally
        {
            Strings.SetLanguage("en");
        }
    }

    [Fact]
    public async Task Empty_country_offers_retry_only_when_nothing_is_available_anywhere()
    {
        await new JsonSettingsService(_settingsPath).SaveAsync(new AppSettings { LastCountryCode = "us" });
        PushCatalog("us");
        await _viewModel.InitializeAsync();
        _viewModel.OnCountryCheckCompleted(new CountryCheckResult("us", 0, 0, RefreshFailed: false));
        _viewModel.OnCountryCheckCompleted(new CountryCheckResult("de", 3, 0, RefreshFailed: false));

        Assert.Equal(CatalogStatus.EmptyCountry, _viewModel.CatalogStatus);
        Assert.Equal(Strings.Get(Strings.Keys.NoServersAnywhere), _viewModel.EmptyCountryHint);
        Assert.True(_viewModel.CanRetryCatalog);
        Assert.True(_viewModel.RetryCatalogCommand.CanExecute(null));
    }

    [Fact]
    public async Task Auto_connect_at_launch_waits_for_the_first_available_server()
    {
        await new JsonSettingsService(_settingsPath).SaveAsync(new AppSettings { AutoConnectOnLaunch = true });
        await _viewModel.InitializeAsync();
        Assert.Empty(_vpn.ConnectAttempts);

        _catalog.Countries["de"] = [TestServers.Make("a", latencyMs: 10)];
        PushCatalog("de");

        var connected = Assert.Single(_vpn.ConnectedWith);
        Assert.Equal("a", connected.Id);
    }

    private void ReportFailed(params string[] countries)
    {
        foreach (var country in countries)
        {
            _viewModel.OnCountryCheckCompleted(new CountryCheckResult(country, 0, 0, RefreshFailed: true));
        }
    }

    private static string Format(string key, params object[] args)
        => string.Format(CultureInfo.InvariantCulture, Strings.Get(key), args);
}
