using System.Net;
using System.Net.Sockets;
using System.Text;
using SCalendarPlus.Infrastructure.Net;

namespace SCalendarPlus.IntegrationTests.Net;

/// <summary>Requests to addresses that users enter never reach internal hosts. No Docker.</summary>
public sealed class PublicHttpHandlerTests
{
    [Theory]
    [InlineData("93.184.215.14")]
    [InlineData("172.32.0.1")]
    [InlineData("100.128.0.1")]
    [InlineData("2606:4700::1111")]
    [InlineData("::ffff:93.184.215.14")]
    public void Public_addresses(string address) => Assert.True(PublicAddress.IsPublic(IPAddress.Parse(address)));

    [Theory]
    [InlineData("0.0.0.0", false)]
    [InlineData("10.1.2.3", true)]
    [InlineData("100.100.100.200", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("169.254.169.254", false)]
    [InlineData("172.31.255.255", true)]
    [InlineData("192.0.0.1", false)]
    [InlineData("192.0.2.1", false)]
    [InlineData("192.88.99.1", false)]
    [InlineData("192.168.1.1", true)]
    [InlineData("198.19.0.1", false)]
    [InlineData("198.51.100.1", false)]
    [InlineData("203.0.113.1", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("::", false)]
    [InlineData("::1", true)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("::ffff:169.254.169.254", false)]
    [InlineData("64:ff9b::7f00:1", false)]
    [InlineData("2001::1", false)]
    [InlineData("2001:db8::1", false)]
    [InlineData("2002:7f00:1::", false)]
    [InlineData("3fff::1", false)]
    [InlineData("fc00::1", true)]
    [InlineData("fd00:ec2::254", true)]
    [InlineData("fe80::1", false)]
    [InlineData("ff02::1", false)]
    public void Other_addresses_are_not_public(string address, bool isPrivateNetwork)
    {
        Assert.False(PublicAddress.IsPublic(IPAddress.Parse(address)));
        Assert.Equal(isPrivateNetwork, PublicAddress.IsPrivateNetwork(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    [InlineData("[::ffff:127.0.0.1]")]
    public async Task Refuses_internal_hosts_before_connecting(string host)
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        using var http = new HttpClient(PublicHttpHandler.Create(TimeSpan.FromSeconds(5)));

        var error = await Assert.ThrowsAnyAsync<HttpRequestException>(() =>
            http.GetAsync(new Uri($"http://{host}:{((IPEndPoint)server.LocalEndpoint).Port}/"), TestContext.Current.CancellationToken));

        Assert.True(AddressNotPublicException.IsCauseOf(error));
        Assert.False(server.Pending());
    }

    [Fact]
    public async Task Private_networks_can_be_allowed_and_redirects_are_not_followed()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var answer = Task.Run(async () =>
        {
            using var client = await server.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
            await using var stream = client.GetStream();
            _ = await stream.ReadAsync(new byte[4096], TestContext.Current.CancellationToken);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 302 Found\r\nLocation: http://169.254.169.254/\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), TestContext.Current.CancellationToken);
        }, TestContext.Current.CancellationToken);
        using var http = new HttpClient(PublicHttpHandler.Create(TimeSpan.FromSeconds(5), allowPrivateNetworks: true));

        using var response = await http.GetAsync(new Uri($"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/"), TestContext.Current.CancellationToken);
        await answer;

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
    }
}
