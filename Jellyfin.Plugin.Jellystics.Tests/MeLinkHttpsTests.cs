using Jellyfin.Plugin.Jellystics.Me;

namespace Jellyfin.Plugin.Jellystics.Tests;

public class MeLinkHttpsTests
{
    private const string Secret = "0123456789abcdef0123456789abcdef";

    private static MeLink NewLink(FakeMeSettings? settings = null) =>
        new(settings ?? new FakeMeSettings(), new FakeHttp(_ => FakeHttp.Text(200, "{}")));

    [Theory]
    [InlineData("localhost")]
    [InlineData("LocalHost")]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.5")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.1")]
    [InlineData("192.168.1.20")]
    [InlineData("169.254.1.1")]
    [InlineData("[::1]")]
    [InlineData("[fd12:3456::1]")]
    [InlineData("[fe80::1]")]
    [InlineData("jellystics")]
    [InlineData("nas.local")]
    public void PrivateHostsMayUseHttp(string host) => Assert.True(MeLink.IsPrivateHost(host));

    [Theory]
    [InlineData("example.com")]
    [InlineData("stats.example.org")]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("172.15.0.1")]
    [InlineData("192.169.0.1")]
    [InlineData("11.0.0.1")]
    [InlineData("[2001:db8::1]")]
    [InlineData("localhost.example.com")]
    public void PublicHostsMustUseHttps(string host) => Assert.False(MeLink.IsPrivateHost(host));

    [Theory]
    [InlineData("https://stats.example.com", "https://stats.example.com")]
    [InlineData("https://8.8.8.8:3000/", "https://8.8.8.8:3000")]
    [InlineData("http://jellystics:3000", "http://jellystics:3000")]
    [InlineData("http://192.168.1.5:3000/", "http://192.168.1.5:3000")]
    public void NormalizeAcceptsHttpsAndPrivateHttp(string input, string expected) => Assert.Equal(expected, MeLink.NormalizeUrl(input));

    [Theory]
    [InlineData("http://stats.example.com")]
    [InlineData("http://8.8.8.8:3000")]
    [InlineData("http://localhost.example.com")]
    public void NormalizeRejectsPublicHttp(string input) => Assert.Null(MeLink.NormalizeUrl(input));

    [Fact]
    public void SaveRefusesPublicHttpWithExplicitMessage()
    {
        var settings = new FakeMeSettings();
        var error = NewLink(settings).Save("http://stats.example.com", Secret);
        Assert.Equal(MeLink.InsecureUrlMessage, error);
        Assert.Equal(0, settings.Saves);
        Assert.Equal(string.Empty, settings.Url);
    }

    [Fact]
    public void SaveOverrideRefusesPublicHttpButAcceptsHttps()
    {
        var settings = new FakeMeSettings();
        var link = NewLink(settings);
        Assert.Equal(MeLink.InsecureUrlMessage, link.SaveOverride("http://stats.example.com"));
        Assert.Equal(string.Empty, settings.UrlOverride);
        Assert.Null(link.SaveOverride("https://stats.example.com"));
        Assert.Equal("https://stats.example.com", settings.UrlOverride);
    }

    [Fact]
    public void MalformedUrlKeepsTheGenericMessage()
    {
        var error = NewLink().Save("ftp://jellystics", Secret);
        Assert.NotNull(error);
        Assert.NotEqual(MeLink.InsecureUrlMessage, error);
    }

    [Fact]
    public void StoredPublicHttpUrlIsIgnoredAndReportedAsBlocked()
    {
        // Saved by an older version before https was enforced.
        var settings = new FakeMeSettings { Url = "http://stats.example.com", Secret = Secret };
        var link = NewLink(settings);
        Assert.False(link.IsLinked);
        Assert.Equal(string.Empty, link.EffectiveUrl);
        Assert.Equal("http://stats.example.com", link.BlockedUrl);
    }

    [Fact]
    public void HttpsOverrideRescuesABlockedPushedUrl()
    {
        var settings = new FakeMeSettings { Url = "http://stats.example.com", Secret = Secret, UrlOverride = "https://stats.example.com" };
        var link = NewLink(settings);
        Assert.True(link.IsLinked);
        Assert.Equal("https://stats.example.com", link.EffectiveUrl);
        Assert.False(link.IsInsecure);
    }

    [Fact]
    public void PrivateHttpIsFlaggedInsecureButUsable()
    {
        var link = NewLink(new FakeMeSettings { Url = "http://jellystics:3000", Secret = Secret });
        Assert.True(link.IsLinked);
        Assert.True(link.IsInsecure);
        Assert.Null(link.BlockedUrl);
    }
}
