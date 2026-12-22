using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Subscriptions;

namespace SCalenderPlus.Application.Tests.Subscriptions;

public sealed class IcsUrlTests
{
    private const string App = "https://app.example.com";

    [Theory]
    [InlineData("https://example.org/a.ics?key=1#top", "https://example.org/a.ics?key=1")]
    [InlineData(" webcal://example.org/a.ics ", "https://example.org/a.ics")]
    [InlineData("WEBCALS://example.org/a%20b.ics", "https://example.org/a%20b.ics")]
    [InlineData("http://example.org:80/a.ics", "http://example.org/a.ics")]
    [InlineData("https://app.example.com/other.ics", "https://app.example.com/other.ics")]
    public void Accepts_web_addresses(string value, string expected) =>
        Assert.Equal(expected, IcsUrl.Parse(value, App, allowPrivateNetworks: false).AbsoluteUri);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("example.org/a.ics")]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://example.org/a.ics")]
    [InlineData("https://user:password@example.org/a.ics")]
    [InlineData("https://example.org:8443/a.ics")]
    [InlineData("https://app.example.com/ical/v1/abc.ics")]
    [InlineData("webcal://APP.example.com/%69cal/v1/abc.ics")]
    public void Refuses_everything_else(string? value) =>
        Assert.Equal(ErrorCodes.ValidationFailed, Assert.Throws<AppException>(() => IcsUrl.Parse(value, App, allowPrivateNetworks: false)).Code);

    [Fact]
    public void Refuses_long_addresses() =>
        Assert.Throws<AppException>(() => IcsUrl.Parse("https://example.org/" + new string('a', 2000), App, allowPrivateNetworks: false));

    [Fact]
    public void Private_networks_may_use_any_port() =>
        Assert.Equal(8080, IcsUrl.Parse("http://nas.local:8080/a.ics", App, allowPrivateNetworks: true).Port);
}
