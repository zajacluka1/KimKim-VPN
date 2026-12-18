using System.Buffers.Binary;
using System.Text;
using VpnClient.Ipc;

namespace VpnClient.Vpn.Tests;

public sealed class IpcProtocolSecurityTests
{
    [Theory]
    [InlineData("null")]
    [InlineData("{ definitely-not-json")]
    public async Task Rejects_null_or_malformed_json_envelopes(string json)
    {
        await using var stream = CreateFrame(json);

        await Assert.ThrowsAsync<InvalidDataException>(
            () => IpcProtocol.ReadAsync(stream, CancellationToken.None));
    }

    [Fact]
    public async Task Rejects_frames_larger_than_the_transport_limit()
    {
        await using var stream = new MemoryStream();
        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, (256 * 1024) + 1);
        await stream.WriteAsync(header);
        stream.Position = 0;

        await Assert.ThrowsAsync<InvalidDataException>(
            () => IpcProtocol.ReadAsync(stream, CancellationToken.None));
    }

    [Fact]
    public async Task Writer_rejects_oversized_envelopes_before_writing()
    {
        await using var stream = new MemoryStream();
        var payload = new { value = new string('x', 256 * 1024) };

        await Assert.ThrowsAsync<InvalidDataException>(
            () => IpcProtocol.WriteAsync(
                stream,
                IpcEnvelope.Request("request-1", IpcCommands.State, payload),
                CancellationToken.None));

        Assert.Equal(0, stream.Length);
    }

    private static MemoryStream CreateFrame(string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var stream = new MemoryStream();
        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        stream.Write(header);
        stream.Write(body);
        stream.Position = 0;
        return stream;
    }
}
