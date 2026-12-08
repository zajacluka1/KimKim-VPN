using VpnClient.Core.Models;

namespace VpnClient.Vpn.Engines;

/// <summary>Управляющий контракт движка с параметрами запуска (для тестов и подмены движка).</summary>
public interface ISingBoxEngineController
{
    Task StartAsync(VpnServerConfiguration configuration, SingBoxRunSettings settings, CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);

    Task<bool> IsRunningAsync(CancellationToken cancellationToken = default);

    /// <summary>Последние строки вывода движка — для диагностики в ошибках и журнале.</summary>
    IReadOnlyList<string> RecentEngineOutput { get; }
}
