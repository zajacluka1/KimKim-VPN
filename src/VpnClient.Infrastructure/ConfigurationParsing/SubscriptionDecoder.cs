using System.Text;

namespace VpnClient.Infrastructure.ConfigurationParsing;

/// <summary>
/// Decodes a bounded subscription response: base64 (including URL-safe variants)
/// or a plain list of share links. Limits prevent a compromised upstream from
/// forcing unbounded allocation or parser work.
/// </summary>
public static class SubscriptionDecoder
{
    public const int MaxRawCharacters = 8 * 1024 * 1024;
    public const int MaxShareLinks = 10_000;
    public const int MaxShareLinkCharacters = 16 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    public static bool TryDecode(string raw, out IReadOnlyList<string> links)
    {
        links = Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true; // пустой источник — валидный случай, список пуст.
        }

        if (raw.Length > MaxRawCharacters)
        {
            return false;
        }

        string? text;
        try
        {
            text = ContainsShareLink(raw) ? raw : TryBase64Decode(raw);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        if (text is null || text.Length > MaxRawCharacters)
        {
            return false;
        }

        var parsedLinks = new List<string>();
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            if (trimmed.Length > MaxShareLinkCharacters || parsedLinks.Count >= MaxShareLinks)
            {
                return false;
            }

            parsedLinks.Add(trimmed);
        }

        links = parsedLinks;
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
            var decoded = StrictUtf8.GetString(bytes);
            return ContainsShareLink(decoded) ? decoded : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
