namespace VpnClient.Core.Models;

public enum ServerAvailability
{
    Available,
    Unavailable,
    Unknown,
}

/// <summary>Чем именно была подтверждена доступность (ТЗ §7.3 — различать типы проверок).</summary>
public enum HealthCheckType
{
    None,
    Icmp,
    Tcp,
    Protocol,
    Connection,
}

public sealed record ServerHealthResult(
    ServerAvailability Availability,
    int? LatencyMs,
    string? FailureReason,
    DateTimeOffset CheckedAt,
    HealthCheckType CheckType = HealthCheckType.None);
