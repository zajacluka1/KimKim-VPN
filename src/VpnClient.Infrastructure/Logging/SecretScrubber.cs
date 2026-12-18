using System.Text.RegularExpressions;

namespace VpnClient.Infrastructure.Logging;

/// <summary>
/// Вырезает секреты из сообщений журнала до записи на диск (ТЗ §13.3):
/// ключ подписки в URL и параметры аутентификации.
/// </summary>
public static partial class SecretScrubber
{
    [GeneratedRegex(@"(?<prefix>[?&;\s""']key=)[A-Za-z0-9]+", RegexOptions.IgnoreCase)]
    private static partial Regex SubscriptionKeyRegex();

    [GeneratedRegex(@"(?<prefix>[""'']?(?:uuid|password|passwd|token|secret|client_secret|api_key|access_key|authorization)[""'']?\s*[:=]\s*[""'']?(?:Bearer\s+)?)[^""'\s,;}]+", RegexOptions.IgnoreCase)]
    private static partial Regex CredentialValueRegex();

    public static string Scrub(string message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return string.Empty;
        }

        var withoutSubscriptionKey = SubscriptionKeyRegex().Replace(message, "${prefix}***");
        return CredentialValueRegex().Replace(withoutSubscriptionKey, "${prefix}***");
    }
}
