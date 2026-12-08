using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VpnClient.Core.Models;

namespace VpnClient.Infrastructure.Storage;

/// <summary>
/// Хранилище конфигураций серверов (секреты) под DPAPI, user scope (ТЗ §13.2).
/// Один блоб-файл: reference → конфигурация.
/// </summary>
public sealed class DpapiConfigStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    private readonly string _filePath;
    private readonly byte[] _entropy;

    public DpapiConfigStore(string filePath, byte[]? entropy = null)
    {
        _filePath = filePath;
        _entropy = entropy ?? [];
    }

    public void Save(IReadOnlyDictionary<string, VpnServerConfiguration> configurations)
    {
        var json = JsonSerializer.Serialize(configurations, Options);
        var protectedData = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(json),
            _entropy,
            DataProtectionScope.CurrentUser);

        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = _filePath + ".tmp";
        File.WriteAllBytes(tempPath, protectedData);
        File.Move(tempPath, _filePath, overwrite: true);
    }

    public IReadOnlyDictionary<string, VpnServerConfiguration> Load()
    {
        if (!File.Exists(_filePath))
        {
            return new Dictionary<string, VpnServerConfiguration>();
        }

        try
        {
            var blob = File.ReadAllBytes(_filePath);
            var json = Encoding.UTF8.GetString(ProtectedData.Unprotect(blob, _entropy, DataProtectionScope.CurrentUser));
            return JsonSerializer.Deserialize<Dictionary<string, VpnServerConfiguration>>(json, Options)
                ?? new Dictionary<string, VpnServerConfiguration>();
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or IOException)
        {
            return new Dictionary<string, VpnServerConfiguration>();
        }
    }
}
