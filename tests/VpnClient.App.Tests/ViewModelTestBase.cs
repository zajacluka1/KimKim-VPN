using System.IO;
using VpnClient.App.ViewModels;
using VpnClient.Core.Models;
using VpnClient.Infrastructure.Storage;

namespace VpnClient.App.Tests;

/// <summary>
/// Общая оснастка тестов ViewModel: каталог-фейк, подключение-фейк, ручной тикер.
/// Без атрибутов [Fact], чтобы наследники не дублировали тесты друг друга.
/// </summary>
public abstract class ViewModelTestBase : IDisposable
{
    protected readonly string _tempDir = Path.Combine(Path.GetTempPath(), "kimkim-vm-" + Guid.NewGuid().ToString("N"));
    protected readonly string _settingsPath;
    protected readonly FakeCatalog _catalog = new();
    protected readonly FakeConnectionManager _vpn = new();
    protected readonly ManualTicker _ticker = new();
    protected readonly List<string> _selectedNotifications = [];
    protected readonly List<string> _refreshRequests = [];
    protected readonly MainViewModel _viewModel;

    protected ViewModelTestBase()
    {
        _settingsPath = Path.Combine(_tempDir, "settings.json");
        var settings = new JsonSettingsService(_settingsPath);
        _viewModel = new MainViewModel(
            _catalog,
            _vpn,
            _vpn.State,
            settings,
            _ticker,
            cc => { _selectedNotifications.Add(cc); return Task.CompletedTask; },
            onRefreshRequested: () => { _refreshRequests.Add("refresh"); return Task.CompletedTask; });
    }

    /// <summary>
    /// Инициализация и доставка каталога, как это делает фоновая служба обновления: списки стран
    /// приходят после старта, и без сохранённой страны ViewModel выбирает её сам по первым результатам.
    /// </summary>
    protected async Task InitializeAsync()
    {
        await _viewModel.InitializeAsync();
        foreach (var (code, servers) in _catalog.Countries.ToArray())
        {
            _viewModel.UpdateCountryServers(code, servers);
        }
    }

    /// <summary>Подать в VM текущее состояние каталога страны (аналог фонового обновления).</summary>
    protected void PushCatalog(string countryCode)
        => _viewModel.UpdateCountryServers(
            countryCode,
            _catalog.Countries.TryGetValue(countryCode, out var list) ? list : []);

    protected static async Task UntilAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(25);
        }

        Assert.Fail("Condition was not met within timeout");
    }

    public void Dispose()
    {
        _viewModel.Dispose();
        _ticker.Dispose();
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
