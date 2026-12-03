using System.Net;
using Wayfarer.Services.TripPhotos;
using Xunit;

namespace Wayfarer.Tests.Services;

/// <summary>Exact provider folder and outbound eligibility at their pure validation seams.</summary>
public sealed class TripPhotoRulesTests
{
    /// <summary>Rules match only directory components below canonical non-overlapping roots and in their named scope.</summary>
    [Fact]
    public void FolderRulesRequireCanonicalPathsAndExactScopedDirectories()
    {
        var rules = new PhotoFolderRules([new("photos", "/library/photos"), new("art", "/library/art")],
            [new("post", ["photos"]), new("portfolio", null)]);
        Assert.True(rules.IsValid());
        Assert.True(rules.Allows("/library/photos/Crete/post/beach.jpg"));
        Assert.True(rules.Allows("/library/art/portfolio/art.jpg"));
        Assert.False(rules.Allows("/library/art/post/art.jpg"));
        Assert.False(rules.Allows("/library/photos/post"));
        Assert.False(rules.Allows("/library/photos/post-old/a.jpg"));
        Assert.False(rules.Allows("/library/photos-old/post/a.jpg"));
        Assert.False(rules.Allows("/library/photos/../post/a.jpg"));
        Assert.False((rules with { Roots = [.. rules.Roots, new("child", "/library/photos/Crete")] }).IsValid());
        Assert.False((rules with { Rules = [new("post", [])] }).IsValid());
        Assert.False((rules with { Rules = [new("post", ["photos", "art"]), new("post", ["art", "photos"])] }).IsValid());
        var denyAll = rules with { Rules = [] };
        Assert.True(denyAll.IsValid());
        Assert.False(denyAll.Allows("/library/photos/post/beach.jpg"));
    }

    /// <summary>Port, endpoint and actual peer all bind a grant. Forbidden destinations remain forbidden under broad CIDRs.</summary>
    [Fact]
    public void OnlyExactLanGrantCanAuthorizePrivatePeers()
    {
        var configured = new PhotoOutboundPolicy.Snapshot(1, new()
        {
            Enabled = true,
            Origins = [new() { Origin = "https://photos.example:8443", PrivateNetworks = ["192.168.1.0/28", "0.0.0.0/0"] }]
        });
        var allowed = PhotoEndpoint.Parse("https://PHOTOS.example:8443/immich") ?? throw new InvalidOperationException();
        Assert.Equal("/immich/", allowed.AbsolutePath);
        Assert.True(configured.AllowsPeer(allowed, IPAddress.Parse("192.168.1.8")));
        Assert.False(configured.AllowsPeer(new Uri("https://photos.example"), IPAddress.Parse("192.168.1.8")));
        Assert.False(configured.AllowsPeer(allowed, IPAddress.Loopback));
        Assert.False(configured.AllowsPeer(allowed, IPAddress.Parse("169.254.169.254")));
        Assert.True(configured.AllowsPeer(new Uri("https://elsewhere.example"), IPAddress.Parse("8.8.8.8")));
        Assert.True(configured.AllowsPeer(new Uri("https://elsewhere.example"), IPAddress.Parse("2001:4860::8888")));
        Assert.False(configured.AllowsPeer(allowed, IPAddress.Parse("2001:db8::1")));
        Assert.Null(PhotoEndpoint.Parse("https://public.example@127.0.0.1"));
        Assert.Null(PhotoEndpoint.Parse("https://2130706433"));
        Assert.Null(PhotoEndpoint.Parse("https://public.example/a/../b"));
        Assert.Null(PhotoEndpoint.Parse("https://public.example/a?b"));
    }
}
