using VpnClient.App.Services;

namespace VpnClient.App.Tests;

/// <summary>Тикер, дергаемый вручную из тестов.</summary>
public sealed class ManualTicker : ITicker
{
    private readonly List<Action> _subscribers = [];

    public Action? LastTickAction { get; private set; }

    public IDisposable Subscribe(Action onTick, TimeSpan interval)
    {
        _subscribers.Add(onTick);
        LastTickAction = onTick;
        return new Subscription(() => _subscribers.Remove(onTick));
    }

    public void Tick()
    {
        foreach (var subscriber in _subscribers.ToArray())
        {
            subscriber();
        }
    }

    public void Dispose() => _subscribers.Clear();

    private sealed class Subscription(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}
