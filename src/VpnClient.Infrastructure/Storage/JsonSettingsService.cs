using System.Text.Json;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Settings;

namespace VpnClient.Infrastructure.Storage;

/// <summary>
/// JSON-хранилище настроек с атомарной записью (temp + rename) и устойчивостью
/// к повреждённому файлу: битрый файл не должен ронять приложение (ТЗ §13.1).
/// </summary>
public sealed class JsonSettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private readonly string _filePath;
    private readonly object _gate = new();

    public JsonSettingsService(string filePath) => _filePath = filePath;

    public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!File.Exists(_filePath))
            {
                return Task.FromResult(new AppSettings());
            }

            try
            {
                var json = File.ReadAllText(_filePath);
                return Task.FromResult(JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings());
            }
            catch (JsonException)
            {
                return Task.FromResult(new AppSettings());
            }
            catch (IOException)
            {
                return Task.FromResult(new AppSettings());
            }
        }
    }

    public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(settings, Options);
            var tempPath = _filePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _filePath, overwrite: true);
        }

        return Task.CompletedTask;
    }
}
