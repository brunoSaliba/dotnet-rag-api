using System.ComponentModel.DataAnnotations;
using System.Net;
using RagApi.Api;

namespace RagApi.IntegrationTests.RateLimiting;

/// <summary>Unitários da API (sem banco): partição por cliente e validação dos proxies confiáveis.</summary>
public sealed class ClientIpTests
{
    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]
    [InlineData("2001:db8:1:2:aaaa:bbbb:cccc:dddd", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:3::1", "2001:db8:1:3::/64")]
    public void Partition_key_maps_ipv4_and_groups_ipv6_by_64(string address, string expected)
    {
        Assert.Equal(expected, ClientIp.PartitionKey(IPAddress.Parse(address)));
    }

    [Fact]
    public void Missing_address_falls_into_a_shared_limited_partition()
    {
        Assert.Equal(ClientIp.Unknown, ClientIp.PartitionKey(null));
    }

    [Theory]
    [InlineData(120, 10, 5, true)]
    [InlineData(10, 10, 10, true)]
    [InlineData(10, 11, 5, false)]
    [InlineData(10, 5, 11, false)]
    [InlineData(0, 1, 1, false)]
    public void Ai_limits_cannot_exceed_the_general_limit(int general, int ask, int uploads, bool valid)
    {
        var options = new RateLimitOptions { RequestsPerMinute = general, AskPerMinute = ask, UploadsPerMinute = uploads };

        Assert.Equal(valid, Validator.TryValidateObject(options, new ValidationContext(options), [], validateAllProperties: true));
    }

    [Theory]
    [InlineData(new[] { "172.30.80.1" }, new string[0], true)]
    [InlineData(new[] { "" }, new[] { " " }, true)]
    [InlineData(new string[0], new[] { "172.30.0.0/16" }, true)]
    [InlineData(new string[0], new[] { "10.0.0.0/8" }, false)]
    [InlineData(new[] { "nginx" }, new string[0], false)]
    [InlineData(new string[0], new[] { "10.0.0.0/33" }, false)]
    [InlineData(new[] { "172.30.80" }, new string[0], false)]
    [InlineData(new[] { "1" }, new string[0], false)]
    [InlineData(new string[0], new[] { "0.0.0.0/0" }, false)]
    [InlineData(new string[0], new[] { "10.0.0.0/15" }, false)]
    [InlineData(new string[0], new[] { "::/0" }, false)]
    [InlineData(new string[0], new[] { "2001:db8::/48" }, true)]
    public void Trusted_proxies_are_validated(string[] proxies, string[] networks, bool valid)
    {
        var options = new NetworkOptions { KnownProxies = [.. proxies], KnownNetworks = [.. networks] };

        Assert.Equal(valid, Validator.TryValidateObject(options, new ValidationContext(options), [], validateAllProperties: true));
    }
}
