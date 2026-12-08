using VpnClient.Core.Models;

namespace VpnClient.Core.Interfaces;

/// <summary>Доступ к конфигурациям серверов каталога по ссылке (секреты не попадают в GUI).</summary>
public interface IConfigurationResolver
{
    bool TryResolve(string configurationReference, out VpnServerConfiguration configuration);
}
