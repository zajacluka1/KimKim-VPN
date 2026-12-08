namespace VpnClient.Core.Models;

/// <summary>Страна подключения. ServersCount не хранится — вычисляется по актуальному каталогу (ТЗ §6.1).</summary>
public sealed record CountryInfo
{
    public required string Code { get; init; }

    /// <summary>Название для UI (локализуется слоем представления).</summary>
    public required string Name { get; init; }

    public required string FlagCode { get; init; }

    public bool IsEnabled { get; init; } = true;
}
