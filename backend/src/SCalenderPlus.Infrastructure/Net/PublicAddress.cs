using System.Net;
using System.Net.Sockets;

namespace SCalenderPlus.Infrastructure.Net;

/// <summary>Which IP addresses count as public internet; everything reserved for other purposes does not.</summary>
public static class PublicAddress
{
    private static readonly IPNetwork[] _notPublicV4 =
    [
        IPNetwork.Parse("0.0.0.0/8"),
        IPNetwork.Parse("10.0.0.0/8"),
        IPNetwork.Parse("100.64.0.0/10"), // carrier-grade NAT, also used by cloud metadata services
        IPNetwork.Parse("127.0.0.0/8"),
        IPNetwork.Parse("169.254.0.0/16"), // link-local, cloud metadata services
        IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.0.0.0/24"),
        IPNetwork.Parse("192.0.2.0/24"),
        IPNetwork.Parse("192.88.99.0/24"),
        IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("198.18.0.0/15"),
        IPNetwork.Parse("198.51.100.0/24"),
        IPNetwork.Parse("203.0.113.0/24"),
        IPNetwork.Parse("224.0.0.0/4"),
        IPNetwork.Parse("240.0.0.0/4"),
    ];

    /// <summary>Only global unicast is public, which leaves out loopback, ULA, link-local, multicast and NAT64.</summary>
    private static readonly IPNetwork _globalUnicastV6 = IPNetwork.Parse("2000::/3");

    private static readonly IPNetwork[] _notPublicV6 =
    [
        IPNetwork.Parse("2001::/23"), // Teredo and other protocol assignments
        IPNetwork.Parse("2001:db8::/32"),
        IPNetwork.Parse("2002::/16"), // 6to4 embeds an IPv4 address
        IPNetwork.Parse("3fff::/20"),
    ];

    private static readonly IPNetwork[] _privateNetworks =
    [
        IPNetwork.Parse("10.0.0.0/8"),
        IPNetwork.Parse("100.64.0.0/10"),
        IPNetwork.Parse("127.0.0.0/8"),
        IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("::1/128"),
        IPNetwork.Parse("fc00::/7"),
    ];

    /// <summary>Loopback and private networks; not link-local, where cloud metadata services answer.</summary>
    public static bool IsPrivateNetwork(IPAddress address)
    {
        address = Unmap(address);
        return _privateNetworks.Any(n => n.Contains(address));
    }

    public static bool IsPublic(IPAddress address)
    {
        address = Unmap(address);
        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => !_notPublicV4.Any(n => n.Contains(address)),
            AddressFamily.InterNetworkV6 => _globalUnicastV6.Contains(address) && !_notPublicV6.Any(n => n.Contains(address)),
            _ => false,
        };
    }

    private static IPAddress Unmap(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }
}
