using VpnClient.Infrastructure.ConfigurationParsing;

namespace VpnClient.Infrastructure.Tests;

public class SubscriptionDecoderTests
{
    [Fact]
    public void Decodes_base64_subscription_body()
    {
        var links = new[] { "vless://uuid@1.2.3.4:443?security=tls#a", "trojan://pw@5.6.7.8:443#b" };
        var raw = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", links)));

        var ok = SubscriptionDecoder.TryDecode(raw, out var decoded);

        Assert.True(ok);
        Assert.Equal(2, decoded.Count);
        Assert.StartsWith("vless://", decoded[0], StringComparison.Ordinal);
        Assert.StartsWith("trojan://", decoded[1], StringComparison.Ordinal);
    }

    [Fact]
    public void Decodes_urlsafe_base64_without_padding()
    {
        var raw = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("ss://abc@host:1#x"))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

        var ok = SubscriptionDecoder.TryDecode(raw, out var decoded);

        Assert.True(ok);
        Assert.Single(decoded);
        Assert.StartsWith("ss://", decoded[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Decodes_plain_link_list()
    {
        var raw = "trojan://pw@h:443#one\r\ntrojan://pw@h2:443#two";

        var ok = SubscriptionDecoder.TryDecode(raw, out var decoded);

        Assert.True(ok);
        Assert.Equal(2, decoded.Count);
    }

    [Fact]
    public void Empty_body_decodes_to_empty_list()
    {
        Assert.True(SubscriptionDecoder.TryDecode("  \n ", out var decoded));
        Assert.Empty(decoded);
    }

    [Fact]
    public void Rejects_oversized_raw_subscription_body()
    {
        var raw = new string('x', SubscriptionDecoder.MaxRawCharacters + 1);

        Assert.False(SubscriptionDecoder.TryDecode(raw, out var links));
        Assert.Empty(links);
    }

    [Fact]
    public void Rejects_a_share_link_that_exceeds_the_length_limit()
    {
        var raw = "vless://host/" + new string('x', SubscriptionDecoder.MaxShareLinkCharacters);

        Assert.False(SubscriptionDecoder.TryDecode(raw, out var links));
        Assert.Empty(links);
    }

    [Fact]
    public void Rejects_a_subscription_with_too_many_share_links()
    {
        var raw = string.Join(
            "\n",
            Enumerable.Repeat("trojan://pw@host:443#node", SubscriptionDecoder.MaxShareLinks + 1));

        Assert.False(SubscriptionDecoder.TryDecode(raw, out var links));
        Assert.Empty(links);
    }

    [Fact]
    public void Rejects_base64_that_decodes_to_invalid_utf8()
    {
        var raw = Convert.ToBase64String([0xff, 0xfe, 0x80]);

        Assert.False(SubscriptionDecoder.TryDecode(raw, out var links));
        Assert.Empty(links);
    }

    [Fact]
    public void Garbage_body_fails()
    {
        Assert.False(SubscriptionDecoder.TryDecode("!!!not-base64-and-no-links!!!", out _));
    }
}
