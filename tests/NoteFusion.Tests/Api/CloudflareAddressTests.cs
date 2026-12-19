using Microsoft.AspNetCore.Http;
using NoteFusion.Api.Common;
using NoteFusion.Api.RateLimiting;
using NoteFusion.Infrastructure.Geo;

namespace NoteFusion.Tests.Api;

/// <summary>
/// Behind Cloudflare the visitor sits one hop further left, but only a request Cloudflare's own header rule stamped
/// with the shared secret may say so: a Worker or WARP also sends from Cloudflare's ranges, straight to the origin.
/// </summary>
public class CloudflareAddressTests
{
    private const string Secret = "test-edge-secret";
    private const string Visitor = "102.89.34.17";
    private const string CloudflareHop = "172.68.10.20";

    private static EdgeSettings Edge(string? secret = Secret) => new() { CloudflareSecret = secret };

    private static DefaultHttpContext Context(string forwardedFor, string? edgeHeader, string? cfConnectingIp = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Forwarded-For"] = forwardedFor;
        if (edgeHeader is not null) context.Request.Headers[EdgeSettings.Header] = edgeHeader;
        if (cfConnectingIp is not null) context.Request.Headers["CF-Connecting-IP"] = cfConnectingIp;
        context.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("10.0.0.5");
        return context;
    }

    [Fact]
    public void Behind_cloudflare_the_address_left_of_its_hop_is_used()
        => Assert.Equal(Visitor, ClientIpAddress.Resolve($"{Visitor}, {CloudflareHop}", "10.0.0.5", 1, true));

    [Fact]
    public void A_cloudflare_hop_without_the_edge_secret_is_not_stepped_past()
        => Assert.Equal(CloudflareHop, ClientIpAddress.Resolve($"{Visitor}, {CloudflareHop}", "10.0.0.5", 1, false));

    [Fact]
    public void The_old_three_argument_overload_never_steps()
        => Assert.Equal(CloudflareHop, ClientIpAddress.Resolve($"{Visitor}, {CloudflareHop}", "10.0.0.5", 1));

    [Fact]
    public void Without_cloudflare_nothing_changes()
        => Assert.Equal(Visitor, ClientIpAddress.Resolve($"185.220.101.4, {Visitor}", "10.0.0.5", 1, true));

    [Fact]
    public void Railways_own_hop_after_cloudflare_is_counted_by_the_trusted_hops()
        // Production: two hops. The chain ends visitor, Cloudflare, Railway edge, and chain[^2] is Cloudflare's.
        => Assert.Equal(Visitor, ClientIpAddress.Resolve($"1.2.3.4, {Visitor}, {CloudflareHop}, 100.64.0.3", "10.0.0.5", 2, true));

    [Fact]
    public void A_short_chain_keeps_the_trusted_hop_even_when_vouched()
        => Assert.Equal(CloudflareHop, ClientIpAddress.Resolve(CloudflareHop, "10.0.0.5", 1, true));

    [Theory]
    [InlineData("173.245.48.1", true)]
    [InlineData("104.16.0.1", true)]
    [InlineData("[2606:4700::1]:443", true)]
    [InlineData("::ffff:172.64.1.1", true)]
    [InlineData("172.68.10.20:443", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("2001:db8::1", false)]
    [InlineData("not an address", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Cloudflare_ranges_match_the_published_list(string? address, bool expected)
        => Assert.Equal(expected, CloudflareRanges.Contains(address));

    [Fact]
    public void A_spoofed_cf_connecting_ip_is_ignored()
    {
        var context = Context($"{Visitor}, {CloudflareHop}", Secret, cfConnectingIp: "1.2.3.4");
        var accessor = new HttpContextAccessor { HttpContext = context };

        var withEdge = new RequestClientIpAddress(accessor, new GeoSettings { TrustedProxyHops = 1 }, Edge()).Current;
        var withoutEdge = new RequestClientIpAddress(accessor, new GeoSettings { TrustedProxyHops = 1 }).Current;

        Assert.Equal(Visitor, withEdge);
        Assert.Equal(CloudflareHop, withoutEdge);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("wrong", false)]
    [InlineData("test-edge-secret", true)]
    [InlineData("TEST-EDGE-SECRET", false)]
    public void Vouches_only_for_the_exact_secret(string? header, bool expected)
        => Assert.Equal(expected, Edge().Vouches(header));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Vouches_never_when_no_secret_is_configured(string? secret)
    {
        Assert.False(Edge(secret).Vouches(""));
        Assert.False(Edge(secret).Vouches(null));
        Assert.False(Edge(secret).Vouches("anything"));
    }

    [Fact]
    public void PartitionKey_uses_the_stepped_address_when_vouched()
    {
        Assert.Equal(Visitor, AuthRateLimiting.PartitionKey(Context($"{Visitor}, {CloudflareHop}", Secret), 1, Edge()));
        Assert.Equal(CloudflareHop, AuthRateLimiting.PartitionKey(Context($"{Visitor}, {CloudflareHop}", "wrong"), 1, Edge()));
        Assert.Equal(CloudflareHop, AuthRateLimiting.PartitionKey(Context($"{Visitor}, {CloudflareHop}", Secret), 1));
    }
}
