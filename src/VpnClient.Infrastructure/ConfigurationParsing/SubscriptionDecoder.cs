using System.Text;

namespace VpnClient.Infrastructure.ConfigurationParsing;

/// <summary>
/// Декодирует тело подписки: base64 (в т.ч. url-safe) от списка share-ссылок,
/// либо готовый список ссылок как есть (ТЗ §5.3 — формат определяется по данным).
/// </summary>
public static class SubscriptionDecoder
{
    public static bool TryDecode(string raw, out IReadOnlyList<string> links)
    {
        links = Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true; // пустой источник — валидный случай, список пуст.
        }

        var text = ContainsShareLink(raw) ? raw : TryBase64Decode(raw);
        if (text is null)
        {
            return false;
        }

        links = text
            .Split('\n', '\r')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToList();
        return true;
    }

    private static bool ContainsShareLink(string text)
        => text.Contains("://", StringComparison.Ordinal);

    private static string? TryBase64Decode(string raw)
    {
        var compact = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (!char.IsWhiteSpace(ch))
            {
                compact.Append(ch);
            }
        }

        var normalized = compact.ToString()
            .Replace('-', '+')
            .Replace('_', '/');
        normalized += new string('=', (4 - normalized.Length % 4) % 4);

        try
        {
            var bytes = Convert.FromBase64String(normalized);
            var decoded = Encoding.UTF8.GetString(bytes);
            return ContainsShareLink(decoded) ? decoded : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
