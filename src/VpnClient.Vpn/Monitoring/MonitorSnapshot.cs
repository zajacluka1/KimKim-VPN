namespace VpnClient.Vpn.Monitoring;

/// <summary>Состояние линии по итогам цикла мониторинга (ТЗ §11).</summary>
public enum VpnLinkState
{
    /// <summary>Туннель и интернет через него доступны.</summary>
    Healthy,

    /// <summary>Первая неудача: туннель жив, проверка не прошла (или наоборот) — реакция пока не нужна.</summary>
    Unstable,

    /// <summary>Подтверждённый сбой — триггер переподключения.</summary>
    Down,
}

public sealed record MonitorSnapshot(
    VpnLinkState State,
    DateTimeOffset CheckedAt,
    long? BytesDownloaded,
    long? BytesUploaded,
    TimeSpan? Uptime,
    string? Detail);
