using System.Text.Json;
using VpnClient.Core.Models;

namespace VpnClient.Infrastructure.Storage;

/// <summary>
/// Дисковый кэш каталога (ТЗ §13.2): только несекретные данные о серверах;
/// конфигурации лежат отдельно в DPAPI-хранилище.
/// </summary>
public static class JsonServersCache
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    public sealed record CountrySnapshot(DateTimeOffset FetchedAt, List<VpnServer> Servers);

    public static void Save(string filePath, IReadOnlyDictionary<string, CountrySnapshot> snapshots)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(snapshots, Options);
        var tempPath = filePath + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, filePath, overwrite: true);
    }

    public static IReadOnlyDictionary<string, CountrySnapshot> Load(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return new Dictionary<string, CountrySnapshot>();
        }

        try
        {
            var json = File.ReadAllText(filePath);
            return JsonSerializer.Deserialize<Dictionary<string, CountrySnapshot>>(json, Options)
                ?? new Dictionary<string, CountrySnapshot>();
        }
        catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException)
        {
            return new Dictionary<string, CountrySnapshot>();
        }
    }
}
