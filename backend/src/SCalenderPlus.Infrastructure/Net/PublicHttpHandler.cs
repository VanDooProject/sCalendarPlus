using System.Net;
using System.Net.Sockets;

namespace SCalenderPlus.Infrastructure.Net;

/// <summary>The host has no public address (it is internal, or its DNS points to an internal address).</summary>
public sealed class AddressNotPublicException : IOException
{
    public AddressNotPublicException()
        : this("The host has no public address.")
    {
    }

    public AddressNotPublicException(string message)
        : base(message)
    {
    }

    public AddressNotPublicException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Whether a failed request failed for this reason (HttpClient wraps it).</summary>
    public static bool IsCauseOf(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException)
        {
            if (exception is AddressNotPublicException)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// HTTP connections for addresses that users enter: they reach the public internet only (no SSRF). The check happens
/// when connecting, on the very address that is connected to, so DNS rebinding cannot get around it. Redirects are
/// not followed: callers do that themselves, to apply their own rules to every address. No proxy and no cookies.
/// </summary>
public static class PublicHttpHandler
{
    /// <param name="allowPrivateNetworks">Also reach loopback and private networks (an operator's choice for self-hosted instances).</param>
    public static SocketsHttpHandler Create(TimeSpan connectTimeout, bool allowPrivateNetworks = false) => new()
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = connectTimeout,
        MaxResponseHeadersLength = 64, // KB
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        UseCookies = false,
        UseProxy = false, // a proxy would resolve the name itself
        ConnectCallback = (context, cancellationToken) => ConnectAsync(context.DnsEndPoint, allowPrivateNetworks, cancellationToken),
    };

    private static async ValueTask<Stream> ConnectAsync(DnsEndPoint endPoint, bool allowPrivateNetworks, CancellationToken cancellationToken)
    {
        var addresses = await Dns.GetHostAddressesAsync(endPoint.Host, cancellationToken).ConfigureAwait(false);
        var allowed = addresses.Where(a => PublicAddress.IsPublic(a) || (allowPrivateNetworks && PublicAddress.IsPrivateNetwork(a))).ToArray();
        if (allowed.Length == 0)
        {
            throw new AddressNotPublicException();
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(allowed, endPoint.Port, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
