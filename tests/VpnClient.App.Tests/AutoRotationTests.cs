using VpnClient.App.ViewModels;

namespace VpnClient.App.Tests;

/// <summary>Авто-режим перебирает серверы при неудачной верификации (§8.2).</summary>
public class AutoRotationTests : MainViewModelTests
{
    [Fact]
    public async Task Auto_mode_rotates_to_next_server_when_verification_fails()
    {
        _catalog.Countries["de"] =
        [
            TestServers.Make("dead", latencyMs: 10), // лучший по задержке, но не подключается
            TestServers.Make("alive", latencyMs: 30),
        ];
        await InitializeAsync();
        _viewModel.IsAutoSelect = true;
        _vpn.FailServerIds.Add("dead");

        _viewModel.ConnectCommand.Execute(null);

        Assert.Equal(["dead", "alive"], _vpn.ConnectAttempts);
        Assert.Equal(["alive"], _vpn.ConnectedWith.Select(s => s.Id));
        Assert.Null(_viewModel.LastError);
    }

    [Fact]
    public async Task Auto_mode_reports_localized_error_after_all_attempts_fail()
    {
        _catalog.Countries["de"] =
        [
            TestServers.Make("a", latencyMs: 10),
            TestServers.Make("b", latencyMs: 20),
            TestServers.Make("c", latencyMs: 30),
        ];
        await InitializeAsync();
        _viewModel.IsAutoSelect = true;
        _vpn.FailServerIds.Add("a");
        _vpn.FailServerIds.Add("b");
        _vpn.FailServerIds.Add("c");

        _viewModel.ConnectCommand.Execute(null);

        Assert.Equal(["a", "b", "c"], _vpn.ConnectAttempts);
        Assert.Empty(_vpn.ConnectedWith);
        Assert.Equal("Server temporarily unavailable", _viewModel.LastError);
    }
}
