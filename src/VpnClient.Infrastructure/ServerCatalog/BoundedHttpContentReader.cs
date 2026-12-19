using System.Text;

namespace VpnClient.Infrastructure.ServerCatalog;

/// <summary>Reads untrusted upstream HTTP text with an explicit byte ceiling and strict UTF-8 decoding.</summary>
internal static class BoundedHttpContentReader
{
    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    public static async Task<string> ReadUtf8Async(
        HttpContent content,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumBytes);

        if (content.Headers.ContentLength is long length && length > maximumBytes)
        {
            throw new InvalidDataException($"Upstream response exceeds the {maximumBytes}-byte limit.");
        }

        await using var source = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[32 * 1024];
        var totalBytes = 0;

        while (true)
        {
            var read = await source.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (read > maximumBytes - totalBytes)
            {
                throw new InvalidDataException($"Upstream response exceeds the {maximumBytes}-byte limit.");
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            totalBytes += read;
        }

        try
        {
            return StrictUtf8.GetString(buffer.GetBuffer(), 0, checked((int)buffer.Length)).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("Upstream response is not valid UTF-8.", ex);
        }
    }
}
