using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using VpnClient.Core.Models;

namespace VpnClient.Infrastructure.ConfigurationParsing;

/// <summary>
/// Нормализация конфигураций в серверные записи каталога. Идентификация — по
/// SHA-256 канонической формы конфигурации: адрес:порт недостаточно (ТЗ §6.2).
/// </summary>
public static partial class ServerNormalizer
{
    /// <summary>Вырезает из имени сервера маркировку поставщика вида "[www.v2nodes.com]" (ТЗ §8.1).</summary>
    [GeneratedRegex(@"\s*\[[^\]]*\.[^\]]*\]")]
    private static partial Regex ProviderMentionRegex();

    /// <summary>Вырезает префикс протокола из имени источника: "🇩🇪 vless-DE-123" → "🇩🇪 DE-123" (ТЗ §6.2/§8.1).</summary>
    [GeneratedRegex(@"(?<=^|\s)(?:vmess|vless|trojan|ss|shadowsocks|hysteria2|tuic)[-_ ]+", RegexOptions.IgnoreCase)]
    private static partial Regex ProtocolPrefixRegex();

    public static VpnServer Create(string countryCode, VpnServerConfiguration configuration, string displayName, DateTimeOffset now)
    {
        var reference = ConfigurationReference(configuration);
        var sanitized = ProtocolPrefixRegex()
            .Replace(ProviderMentionRegex().Replace(displayName, string.Empty).Trim(), string.Empty)
            .Trim('-', ' ', '·');
        return new VpnServer
        {
            Id = reference[..16],
            CountryCode = countryCode.ToLowerInvariant(),
            DisplayName = string.IsNullOrWhiteSpace(sanitized) ? $"{configuration.Host}:{configuration.Port}" : sanitized,
            Host = configuration.Host,
            Port = configuration.Port,
            IsAvailable = false,
            LastSeenAt = now,
            ConfigurationReference = reference,
        };
    }

    public static string ConfigurationReference(VpnServerConfiguration configuration)
    {
        var canonical = new StringBuilder(256);
        Append(canonical, "protocol", configuration.Protocol.ToString());
        Append(canonical, "transport", configuration.Transport.ToString());
        Append(canonical, "security", configuration.Security.ToString());
        Append(canonical, "host", configuration.Host);
        Append(canonical, "port", configuration.Port.ToString(CultureInfo.InvariantCulture));
        Append(canonical, "uuid", configuration.Uuid);
        Append(canonical, "alter-id", configuration.AlterId.ToString(CultureInfo.InvariantCulture));
        Append(canonical, "cipher", configuration.SecurityCipher);
        Append(canonical, "password", configuration.Password);
        Append(canonical, "method", configuration.Method);
        Append(canonical, "flow", configuration.Flow);
        Append(canonical, "path", configuration.Path);
        Append(canonical, "host-header", configuration.HostHeader);
        Append(canonical, "early-data", configuration.MaxEarlyData.ToString(CultureInfo.InvariantCulture));
        Append(canonical, "service-name", configuration.ServiceName);
        Append(canonical, "server-name", configuration.ServerName);
        Append(canonical, "alpn", configuration.Alpn is null ? null : string.Join(',', configuration.Alpn));
        Append(canonical, "fingerprint", configuration.Fingerprint);
        Append(canonical, "reality-pbk", configuration.RealityPublicKey);
        Append(canonical, "reality-sid", configuration.RealityShortId);

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static void Append(StringBuilder builder, string key, string? value)
    {
        if (value is not null)
        {
            builder.Append(key).Append('=').Append(value).Append('\n');
        }
    }
}
