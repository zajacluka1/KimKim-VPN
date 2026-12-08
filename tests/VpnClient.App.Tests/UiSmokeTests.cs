using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VpnClient.App.ViewModels;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Core.Services;
using VpnClient.Core.Settings;
using VpnClient.Infrastructure.ServerCatalog;
using VpnClient.Infrastructure.Storage;

namespace VpnClient.App.Tests;

/// <summary>
/// Дымовой тест интерфейса: окно и все страницы строятся в каждом состоянии каталога и
/// подключения. Ошибки вида «Cannot find resource» и невалидные шаблоны компилятор XAML
/// не видит — они всплывают только при построении визуального дерева.
/// </summary>
public sealed class UiSmokeTests
{
    [Fact]
    public void Shell_and_pages_build_in_every_catalog_and_connection_state()
    {
        UiThread.Run(() =>
        {
            Exercise("first launch, servers are being checked", savedCountry: null, deliver: false);
            Exercise("servers available", "de", deliver: true);
            Exercise("saved country without servers", "am", deliver: true);
            Exercise("server list could not be loaded", null, deliver: false, (vm, _) =>
            {
                foreach (var code in new[] { "de", "nl", "us", "gb" })
                {
                    vm.OnCountryCheckCompleted(new CountryCheckResult(code, 0, 0, RefreshFailed: true));
                }
            });
            Exercise("no servers in any country", null, deliver: false, (vm, _) =>
            {
                foreach (var country in CountryCatalog.All)
                {
                    vm.OnCountryCheckCompleted(new CountryCheckResult(country.Code, 0, 0, RefreshFailed: false));
                }
            });
            Exercise("connecting", "de", deliver: true, (_, vpn) => vpn.State.Force(VpnConnectionState.Connecting));
            Exercise("connected", "de", deliver: true, (_, vpn) => vpn.State.Force(VpnConnectionState.Connected));
            Exercise("connection error", "de", deliver: true, (_, vpn) => vpn.State.Force(VpnConnectionState.Error));
        });
    }

    private static void Exercise(string name, string? savedCountry, bool deliver, Action<MainViewModel, FakeConnectionManager>? arrange = null)
    {
        var settings = new JsonSettingsService(Path.Combine(Path.GetTempPath(), "kimkim-ui-" + Guid.NewGuid().ToString("N"), "settings.json"));
        if (savedCountry is not null)
        {
            settings.SaveAsync(new AppSettings { LastCountryCode = savedCountry }).GetAwaiter().GetResult();
        }

        var catalog = new UiCatalog();
        var vpn = new FakeConnectionManager();
        var ticker = new ManualTicker();
        var viewModel = new MainViewModel(catalog, vpn, vpn.State, settings, ticker);
        MainWindow? window = null;
        try
        {
            viewModel.InitializeAsync().GetAwaiter().GetResult();
            if (deliver)
            {
                foreach (var country in CountryCatalog.All)
                {
                    var servers = catalog.GetServersAsync(country.Code).GetAwaiter().GetResult();
                    viewModel.UpdateCountryServers(country.Code, servers);
                    viewModel.OnCountryCheckCompleted(new CountryCheckResult(
                        country.Code, servers.Count, servers.Count(server => server.IsAvailable), RefreshFailed: false));
                }
            }

            arrange?.Invoke(viewModel, vpn);

            window = new MainWindow
            {
                DataContext = viewModel,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -30000,
                ShowInTaskbar = false,
                ShowActivated = false,
            };
            window.Show();
            foreach (var page in new[] { AppPage.Home, AppPage.Servers, AppPage.Settings })
            {
                viewModel.NavigateTo(page);
                UiThread.Pump();
                window.UpdateLayout();
                new RenderTargetBitmap(1100, 700, 96, 96, PixelFormats.Pbgra32).Render(window);

                // Проверка самой проверки: страница действительно построена, шаблоны списков применены.
                var tree = Descendants(window).ToList();
                var pickers = tree.OfType<VpnClient.App.Controls.CardComboBox>().ToList();
                var where = $"'{name}' / {page}";
                Assert.True(tree.Count > 40, $"{where}: visual tree has only {tree.Count} elements");
                Assert.True(page == AppPage.Settings ? pickers.Count == 0 : pickers.Count >= 1, $"{where}: pickers = {pickers.Count}");
                Assert.True(pickers.All(picker => VisualTreeHelper.GetChildrenCount(picker) > 0), $"{where}: picker template not applied");
            }

            window.Close();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"UI failed to build in state '{name}': {ex.Message}", ex);
        }
        finally
        {
            window?.Close(); // и после неудачи: окно не должно пережить свой ViewModel
            viewModel.Dispose();
            ticker.Dispose();
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            foreach (var child in Descendants(VisualTreeHelper.GetChild(root, i)))
            {
                yield return child;
            }
        }
    }

    private sealed class UiCatalog : IServerCatalogProvider
    {
        public Task<IReadOnlyList<CountryInfo>> GetCountriesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CountryCatalog.SortedByName());

        public Task<IReadOnlyList<VpnServer>> GetServersAsync(string countryCode, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<VpnServer>>(countryCode == "de"
                ? [Server("de-1", 24), Server("de-2", 48)]
                : []);

        public Task RefreshAsync(string countryCode, CancellationToken cancellationToken = default) => GetServersAsync(countryCode, cancellationToken);

        private static VpnServer Server(string id, int latency) => new()
        {
            Id = id,
            CountryCode = "de",
            DisplayName = "Frankfurt " + id,
            Host = "192.0.2.1",
            Port = 443,
            IsAvailable = true,
            LatencyMs = latency,
            ConfigurationReference = "ref-" + id,
        };
    }
}
