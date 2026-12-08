using VpnClient.Core.Models;
using VpnClient.Core.Services;
using Xunit;

namespace VpnClient.Core.Tests;

public class VpnStateMachineTests
{
    public static TheoryData<VpnConnectionState, VpnConnectionState> AllowedTransitions => new()
    {
        // Нормальный цикл подключения.
        { VpnConnectionState.Disconnected, VpnConnectionState.Preparing },
        { VpnConnectionState.Preparing, VpnConnectionState.Connecting },
        { VpnConnectionState.Connecting, VpnConnectionState.Connected },
        { VpnConnectionState.Connected, VpnConnectionState.Disconnecting },
        { VpnConnectionState.Disconnecting, VpnConnectionState.Disconnected },

        // Восстановление и отказ.
        { VpnConnectionState.Connected, VpnConnectionState.Reconnecting },
        { VpnConnectionState.Reconnecting, VpnConnectionState.Connected },
        { VpnConnectionState.Reconnecting, VpnConnectionState.Connecting },
        { VpnConnectionState.Connecting, VpnConnectionState.Error },
        { VpnConnectionState.Error, VpnConnectionState.Disconnected },
        { VpnConnectionState.Error, VpnConnectionState.Connecting },

        // Отмена во время подключения (ТЗ §16.2).
        { VpnConnectionState.Connecting, VpnConnectionState.Disconnecting },
        { VpnConnectionState.Preparing, VpnConnectionState.Disconnecting },
    };

    public static TheoryData<VpnConnectionState, VpnConnectionState> ForbiddenTransitions => new()
    {
        { VpnConnectionState.Disconnected, VpnConnectionState.Connected },
        { VpnConnectionState.Connected, VpnConnectionState.Preparing },
        { VpnConnectionState.Disconnecting, VpnConnectionState.Connecting },
        { VpnConnectionState.Disconnected, VpnConnectionState.Disconnecting },
        { VpnConnectionState.Connected, VpnConnectionState.Connected },
    };

    [Theory]
    [MemberData(nameof(AllowedTransitions))]
    public void Allows_valid_transition(VpnConnectionState from, VpnConnectionState to)
    {
        var machine = new VpnStateMachine();
        machine.Force(from);
        Assert.True(machine.TryTransition(to));
        Assert.Equal(to, machine.Current);
    }

    [Theory]
    [MemberData(nameof(ForbiddenTransitions))]
    public void Rejects_invalid_transition(VpnConnectionState from, VpnConnectionState to)
    {
        var machine = new VpnStateMachine();
        machine.Force(from);
        Assert.False(machine.TryTransition(to));
        Assert.Equal(from, machine.Current);
    }

    [Fact]
    public void Raises_event_on_successful_transition_only()
    {
        var machine = new VpnStateMachine();
        var raised = new List<VpnConnectionState>();
        machine.StateChanged += (_, state) => raised.Add(state);

        Assert.True(machine.TryTransition(VpnConnectionState.Preparing));
        Assert.False(machine.TryTransition(VpnConnectionState.Connected)); // Preparing -> Connected запрещён

        Assert.Equal([VpnConnectionState.Preparing], raised);
    }
}
