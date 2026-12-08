namespace VpnClient.App.ViewModels;

/// <summary>
/// Скользящее окно последних замеров скорости (бит/с; null — замер недоступен).
/// Потокобезопасно: снимки приходят из монитора, читает — контрол графика в UI-потоке.
/// </summary>
public sealed class TrafficHistory
{
    public const int Capacity = 60;

    private readonly object _gate = new();
    private readonly double?[] _download = new double?[Capacity];
    private readonly double?[] _upload = new double?[Capacity];
    private int _start;
    private int _count;

    public event EventHandler? Changed;

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _count;
            }
        }
    }

    public void Add(double? downloadBps, double? uploadBps)
    {
        lock (_gate)
        {
            if (_count == Capacity)
            {
                _download[_start] = downloadBps;
                _upload[_start] = uploadBps;
                _start = (_start + 1) % Capacity;
            }
            else
            {
                var index = (_start + _count) % Capacity;
                _download[index] = downloadBps;
                _upload[index] = uploadBps;
                _count++;
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        lock (_gate)
        {
            _start = 0;
            _count = 0;
            Array.Clear(_download);
            Array.Clear(_upload);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Копирует окно (старые → новые) в буферы длиной не меньше <see cref="Capacity"/>.</summary>
    public void CopyTo(double?[] download, double?[] upload)
    {
        lock (_gate)
        {
            Array.Clear(download, 0, _count);
            Array.Clear(upload, 0, _count);
            for (var i = 0; i < _count; i++)
            {
                var index = (_start + i) % Capacity;
                download[i] = _download[index];
                upload[i] = _upload[index];
            }
        }
    }
}
