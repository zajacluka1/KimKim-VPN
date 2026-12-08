namespace VpnClient.App.Services;

/// <summary>Тикер для аптайма/периодических обновлений UI (заменяется в тестах).</summary>
public interface ITicker : IDisposable
{
    IDisposable Subscribe(Action onTick, TimeSpan interval);
}

public sealed class DispatcherTicker : ITicker
{
    private readonly List<System.Timers.Timer> _timers = [];

    public IDisposable Subscribe(Action onTick, TimeSpan interval)
    {
        var timer = new System.Timers.Timer(interval) { AutoReset = true };
        timer.Elapsed += (_, _) => onTick();
        timer.Start();
        lock (_timers)
        {
            _timers.Add(timer);
        }

        return new Subscription(timer, () => { lock (_timers) { _timers.Remove(timer); } });
    }

    public void Dispose()
    {
        lock (_timers)
        {
            foreach (var timer in _timers)
            {
                timer.Dispose();
            }

            _timers.Clear();
        }
    }

    private sealed class Subscription(System.Timers.Timer timer, Action dispose) : IDisposable
    {
        public void Dispose()
        {
            timer.Dispose();
            dispose();
        }
    }
}
