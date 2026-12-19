using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;

namespace VpnClient.Service;

/// <summary>
/// Stores a small, bounded set of validated configurations received from the GUI.
/// The service uses user-scope DPAPI data only after it has crossed the authenticated
/// local IPC boundary and passed VpnServerConfigurationValidator.
/// </summary>
public sealed class PushedConfigurationResolver : IConfigurationResolver
{
    private const int MaxRetainedConfigurations = 8;
    private readonly object _gate = new();
    private readonly Dictionary<string, VpnServerConfiguration> _configurations = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _insertionOrder = new();

    public void Put(string configurationReference, VpnServerConfiguration configuration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configurationReference);
        ArgumentNullException.ThrowIfNull(configuration);

        lock (_gate)
        {
            if (_configurations.Remove(configurationReference))
            {
                _insertionOrder.Remove(configurationReference);
            }

            _configurations.Add(configurationReference, configuration);
            _insertionOrder.AddLast(configurationReference);

            while (_configurations.Count > MaxRetainedConfigurations)
            {
                var oldest = _insertionOrder.First;
                if (oldest is null)
                {
                    break;
                }

                _insertionOrder.RemoveFirst();
                _configurations.Remove(oldest.Value);
            }
        }
    }

    public bool TryResolve(string configurationReference, out VpnServerConfiguration configuration)
    {
        lock (_gate)
        {
            return _configurations.TryGetValue(configurationReference, out configuration!);
        }
    }

    /// <summary>Clears in-memory credentials once the service has disconnected.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _configurations.Clear();
            _insertionOrder.Clear();
        }
    }
}
