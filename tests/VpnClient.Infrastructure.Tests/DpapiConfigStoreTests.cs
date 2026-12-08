using VpnClient.Core.Models;
using VpnClient.Infrastructure.Storage;

namespace VpnClient.Infrastructure.Tests;

public class DpapiConfigStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "kimkim-dpapi-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Roundtrips_configurations()
    {
        var path = Path.Combine(_tempDir, "configs.bin");
        var store = new DpapiConfigStore(path);
        var config = new VpnServerConfiguration
        {
            Protocol = VpnProtocolKind.Vless,
            Transport = VpnTransportKind.Tcp,
            Security = VpnSecurityKind.Reality,
            Host = "1.2.3.4",
            Port = 443,
            Uuid = "uuid-1",
            Flow = "xtls-rprx-vision",
            RealityPublicKey = "PBK",
            RealityShortId = "SID",
            ServerName = "s.example.com",
        };

        store.Save(new Dictionary<string, VpnServerConfiguration> { ["ref1"] = config });
        var loaded = store.Load();

        var restored = Assert.Single(loaded.Values);
        Assert.Equal(config, restored);
    }

    [Fact]
    public void Stored_file_is_not_plaintext()
    {
        var path = Path.Combine(_tempDir, "configs.bin");
        var store = new DpapiConfigStore(path);
        store.Save(new Dictionary<string, VpnServerConfiguration>
        {
            ["ref"] = new VpnServerConfiguration
            {
                Protocol = VpnProtocolKind.Trojan,
                Transport = VpnTransportKind.Tcp,
                Security = VpnSecurityKind.Tls,
                Host = "h",
                Port = 1,
                Password = "SECRET-PASSWORD-VALUE",
            },
        });

        var raw = File.ReadAllText(path);
        Assert.DoesNotContain("SECRET-PASSWORD-VALUE", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Host\"", raw, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_file_loads_empty()
    {
        var store = new DpapiConfigStore(Path.Combine(_tempDir, "none.bin"));
        Assert.Empty(store.Load());
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
