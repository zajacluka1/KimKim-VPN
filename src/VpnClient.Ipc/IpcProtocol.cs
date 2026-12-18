using System.Buffers.Binary;
using System.Text.Json;

namespace VpnClient.Ipc;

/// <summary>Кадрирование IPC: 4 байта длины (LE) + JSON-конверт. Без внешних зависимостей.</summary>
public static class IpcProtocol
{
    private const int MaxFrameBytes = 256 * 1024;

    public static async Task WriteAsync(Stream stream, IpcEnvelope envelope, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(envelope);
        if (body.Length <= 0 || body.Length > MaxFrameBytes)
        {
            throw new InvalidDataException($"IPC frame exceeds the {MaxFrameBytes}-byte limit.");
        }

        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await stream.WriteAsync(header, cancellationToken);
        await stream.WriteAsync(body, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    /// <summary>null — поток закрыт корректно.</summary>
    public static async Task<IpcEnvelope?> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[4];
        if (!await ReadExactAsync(stream, header, cancellationToken))
        {
            return null;
        }

        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > MaxFrameBytes)
        {
            throw new InvalidDataException($"Invalid IPC frame length: {length}");
        }

        var body = new byte[length];
        if (!await ReadExactAsync(stream, body, cancellationToken))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<IpcEnvelope>(body)
                ?? throw new InvalidDataException("IPC frame contains a null envelope.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("IPC frame contains malformed JSON.", ex);
        }
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var chunk = await stream.ReadAsync(buffer.AsMemory(read), cancellationToken);
            if (chunk == 0)
            {
                return false;
            }

            read += chunk;
        }

        return true;
    }
}
