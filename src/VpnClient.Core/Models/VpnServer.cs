namespace VpnClient.Core.Models;

/// <summary>
/// Сервер из каталога. Записи обновляются на месте при фоновом обновлении
/// (ТЗ §7.4), поэтому — изменяемый класс, а не record.
/// </summary>
public sealed class VpnServer
{
    public required string Id { get; init; }

    public required string CountryCode { get; init; }

    public required string DisplayName { get; set; }

    public required string Host { get; init; }

    public required int Port { get; init; }

    /// <summary>Последняя измеренная задержка в мс; null — не измерялась.</summary>
    public int? LatencyMs { get; set; }

    public DateTimeOffset? LastCheckedAt { get; set; }

    public DateTimeOffset? LastSuccessfulCheckAt { get; set; }

    /// <summary>Доступен по данным проверок; до первой проверки — false + Availability = Unknown в health-модели.</summary>
    public bool IsAvailable { get; set; }

    /// <summary>Счётчик последовательных неудачных проверок (правило «2 подряд → исключить», ТЗ §7.4).</summary>
    public int ConsecutiveFailures { get; set; }

    public DateTimeOffset? LastSeenAt { get; set; }

    /// <summary>Ссылка на конфигурацию во внутреннем хранилище (секреты туда не входят в GUI-связывание).</summary>
    public required string ConfigurationReference { get; init; }
}
