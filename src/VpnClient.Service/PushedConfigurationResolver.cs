using System.Collections.Concurrent;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;

namespace VpnClient.Service;

/// <summary>
/// Резолвер конфигураций на стороне службы: GUI передаёт конфигурацию в каждом
/// запросе connect (DPAPI user-scope службе-SYSTEM недоступен, поэтому
/// секреты приходят только по локальному IPC-каналу).
/// </summary>
public sealed class PushedConfigurationResolver : IConfigurationResolver
{
    private readonly ConcurrentDictionary<string, VpnServerConfiguration> _configurations = new(StringComparer.Ordinal);

    public void Put(string configurationReference, VpnServerConfiguration configuration)
        => _configurations[configurationReference] = configuration;

    public bool TryResolve(string configurationReference, out VpnServerConfiguration configuration)
        => _configurations.TryGetValue(configurationReference, out configuration!);
}
