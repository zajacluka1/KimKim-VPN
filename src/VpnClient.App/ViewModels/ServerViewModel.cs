using VpnClient.App.Localization;
using VpnClient.App.Mvvm;
using VpnClient.Core.Models;

namespace VpnClient.App.ViewModels;

/// <summary>
/// Строка списка серверов: имя + задержка («87 ms» или «—» для Unknown, §7.5)
/// и оценка задержки (уровень, доля кольца, подпись) для списка и панели деталей.
/// </summary>
public sealed class ServerViewModel(VpnServer server) : ObservableObject
{
    private int? _latencyMs = server.LatencyMs;
    private bool _isAvailable = server.IsAvailable;
    private DateTimeOffset? _lastSuccessfulCheckAt = server.LastSuccessfulCheckAt;
    private int _latencyLevel = LatencyLevelOf(server.LatencyMs);
    private double _latencyQuality = LatencyQualityOf(server.LatencyMs);
    private string _latencyQualityText = LatencyQualityTextOf(server.LatencyMs);
    private string _lastCheckText = FormatLastCheck(server.LastSuccessfulCheckAt);
    private bool _isPicked;

    public VpnServer Server { get; } = server;

    /// <summary>Выбрана вручную как цель подключения (подсветка в «Quick connect»).</summary>
    public bool IsPicked
    {
        get => _isPicked;
        set => Set(ref _isPicked, value);
    }

    public string Id => Server.Id;

    public string DisplayName => Server.DisplayName;

    public int? LatencyMs
    {
        get => _latencyMs;
        private set => Set(ref _latencyMs, value);
    }

    public string LatencyText => LatencyMs is { } ms ? $"{ms} ms" : "—";

    public string DisplayText => $"{DisplayName} · {LatencyText}";

    /// <summary>0 — не измерена, 1..4 — чем больше, тем лучше задержка.</summary>
    public int LatencyLevel
    {
        get => _latencyLevel;
        private set => Set(ref _latencyLevel, value);
    }

    /// <summary>Доля кольца шкалы задержки, 0..1 (0 — не измерена).</summary>
    public double LatencyQuality
    {
        get => _latencyQuality;
        private set => Set(ref _latencyQuality, value);
    }

    public string LatencyQualityText
    {
        get => _latencyQualityText;
        private set => Set(ref _latencyQualityText, value);
    }

    /// <summary>Локальное время последней успешной проверки («14:03») или «—».</summary>
    public string LastCheckText
    {
        get => _lastCheckText;
        private set => Set(ref _lastCheckText, value);
    }

    public static int LatencyLevelOf(int? latencyMs) => latencyMs switch
    {
        null => 0,
        <= 60 => 4,
        <= 120 => 3,
        <= 200 => 2,
        _ => 1,
    };

    /// <summary>30 мс и меньше — полное кольцо, далее линейно до минимума при 300 мс.</summary>
    public static double LatencyQualityOf(int? latencyMs) => latencyMs switch
    {
        null => 0,
        _ => Math.Clamp(1 - (latencyMs.Value - 30) / 270.0, 0.08, 1.0),
    };

    private static string LatencyQualityTextOf(int? latencyMs) => Strings.Get(LatencyLevelOf(latencyMs) switch
    {
        4 => Strings.Keys.LatencyGood,
        3 => Strings.Keys.LatencyFair,
        0 => Strings.Keys.LatencyUnknown,
        _ => Strings.Keys.LatencyPoor,
    });

    private static string FormatLastCheck(DateTimeOffset? moment)
        => moment is { } value ? value.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) : "—";

    /// <summary>Обновление на месте — список не пересоздаётся (§7.4/§7.6).</summary>
    public void RefreshFrom(VpnServer source)
    {
        LatencyMs = source.LatencyMs;
        Set(ref _isAvailable, source.IsAvailable);
        Set(ref _lastSuccessfulCheckAt, source.LastSuccessfulCheckAt);
        LatencyLevel = LatencyLevelOf(source.LatencyMs);
        LatencyQuality = LatencyQualityOf(source.LatencyMs);
        LatencyQualityText = LatencyQualityTextOf(source.LatencyMs);
        LastCheckText = FormatLastCheck(source.LastSuccessfulCheckAt);
        Raise(nameof(DisplayText));
    }

    /// <summary>Пересчёт подписей после смены языка.</summary>
    public void RefreshTexts()
    {
        LatencyQualityText = LatencyQualityTextOf(LatencyMs);
        LastCheckText = FormatLastCheck(_lastSuccessfulCheckAt);
        Raise(nameof(LatencyText));
        Raise(nameof(DisplayText));
    }
}
