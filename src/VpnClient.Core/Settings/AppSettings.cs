namespace VpnClient.Core.Settings;

/// <summary>Пользовательские настройки (ТЗ §13.1). Секреты сюда не входят.</summary>
public sealed class AppSettings
{
    public string? LastCountryCode { get; set; }

    public string? LastServerId { get; set; }

    public bool AutoServerSelection { get; set; } = true;

    public bool AutoConnectOnLaunch { get; set; }

    public bool AutoConnectOnNetworkRestored { get; set; }

    public bool StartWithWindows { get; set; }

    public bool MinimizeToTray { get; set; } = true;

    /// <summary>"en" | "es".</summary>
    public string Language { get; set; } = "en";

    /// <summary>"dark" | "light" | "system".</summary>
    public string Theme { get; set; } = "dark";

    public int CatalogRefreshMinutes { get; set; } = 15;

    public int CatalogTimeoutSeconds { get; set; } = 15;

    public int HealthCheckTimeoutSeconds { get; set; } = 2;

    public int MaxConcurrentChecks { get; set; } = 20;

    public int LatencyRefreshSeconds { get; set; } = 60;

    public int VpnConnectTimeoutSeconds { get; set; } = 30;

    public int VpnDisconnectTimeoutSeconds { get; set; } = 15;

    public int MonitorIntervalSeconds { get; set; } = 7;

    public int ReconnectMaxAttempts { get; set; } = 10;

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}
