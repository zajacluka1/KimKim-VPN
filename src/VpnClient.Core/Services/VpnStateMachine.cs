using VpnClient.Core.Models;

namespace VpnClient.Core.Services;

/// <summary>
/// Потокобезопасная машина состояний подключения. Единственный источник истины
/// о состоянии (ТЗ §6.3): визуальный статус не хранится в ViewModel отдельно.
/// </summary>
public sealed class VpnStateMachine
{
    private static readonly IReadOnlyDictionary<VpnConnectionState, VpnConnectionState[]> Transitions =
        new Dictionary<VpnConnectionState, VpnConnectionState[]>
        {
            [VpnConnectionState.Disconnected] = [VpnConnectionState.Preparing, VpnConnectionState.Connecting, VpnConnectionState.Error],
            [VpnConnectionState.Preparing] = [VpnConnectionState.Connecting, VpnConnectionState.Disconnecting, VpnConnectionState.Error],
            [VpnConnectionState.Connecting] = [VpnConnectionState.Connected, VpnConnectionState.Reconnecting, VpnConnectionState.Disconnecting, VpnConnectionState.Error],
            [VpnConnectionState.Connected] = [VpnConnectionState.Reconnecting, VpnConnectionState.Disconnecting, VpnConnectionState.Error],
            [VpnConnectionState.Reconnecting] = [VpnConnectionState.Connecting, VpnConnectionState.Connected, VpnConnectionState.Disconnecting, VpnConnectionState.Error],
            [VpnConnectionState.Disconnecting] = [VpnConnectionState.Disconnected, VpnConnectionState.Error],
            [VpnConnectionState.Error] = [VpnConnectionState.Preparing, VpnConnectionState.Connecting, VpnConnectionState.Reconnecting, VpnConnectionState.Disconnected],
        };

    private readonly object _gate = new();

    public event EventHandler<VpnConnectionState>? StateChanged;

    public VpnConnectionState Current { get; private set; } = VpnConnectionState.Disconnected;

    public bool CanTransition(VpnConnectionState target) =>
        Transitions[Current].Contains(target);

    /// <summary>Пытается перейти; false — переход из текущего состояния запрещён.</summary>
    public bool TryTransition(VpnConnectionState target)
    {
        VpnConnectionState previous;
        lock (_gate)
        {
            if (!Transitions[Current].Contains(target))
            {
                return false;
            }

            previous = Current;
            Current = target;
        }

        StateChanged?.Invoke(this, target);
        return true;
    }

    /// <summary>Принудительный сброс (восстановление после аварии движка/службы).</summary>
    public void Force(VpnConnectionState target)
    {
        lock (_gate)
        {
            Current = target;
        }

        StateChanged?.Invoke(this, target);
    }
}
