using System.Text.Json;
using VpnClient.Vpn.Engines;

namespace VpnClient.Vpn.Monitoring;

public sealed record ClashApiSnapshot(bool Alive, long? DownloadTotal, long? UploadTotal);

/// <summary>Клиент clash_api движка: живость + счётчики трафика.</summary>
public interface IClashApiClient
{
    Task<ClashApiSnapshot> FetchAsync(SingBoxRunSettings settings, CancellationToken cancellationToken = default);
}

public sealed class HttpClashApiClient : IClashApiClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };

    public async Task<ClashApiSnapshot> FetchAsync(SingBoxRunSettings settings, CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{settings.ClashApiPort}/connections");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", settings.ClashApiSecret);
            using var response = await Http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new ClashApiSnapshot(false, null, null);
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var root = doc.RootElement;
            return new ClashApiSnapshot(
                true,
                root.TryGetProperty("downloadTotal", out var down) && down.ValueKind == JsonValueKind.Number
                    ? down.GetInt64()
                    : null,
                root.TryGetProperty("uploadTotal", out var up) && up.ValueKind == JsonValueKind.Number
                    ? up.GetInt64()
                    : null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new ClashApiSnapshot(false, null, null);
        }
    }
}
