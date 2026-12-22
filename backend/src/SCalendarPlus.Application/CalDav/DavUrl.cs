namespace SCalendarPlus.Application.CalDav;

/// <summary>Rules for the addresses of external CalDAV servers. Which IP addresses their hosts may have is checked when connecting.</summary>
public static class DavUrl
{
    /// <summary>Providers that spread one account over several hosts of the same domain.</summary>
    private static readonly string[] _multiHostDomains = ["icloud.com"];

    /// <summary>https on the default port, without credentials; anything goes for operators who allow private networks.</summary>
    public static bool IsAllowed(Uri url, bool allowPrivateNetworks)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.IsAbsoluteUri
            && url.UserInfo.Length == 0
            && url.Host.Length > 0
            && (allowPrivateNetworks
                ? url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp
                : url.Scheme == Uri.UriSchemeHttps && url.Port is 443 or 8443);
    }

    /// <summary>
    /// Whether the password for <paramref name="origin"/> may also be sent to <paramref name="target"/>: the same
    /// host, a host below it, or another host of a provider known to use several. Never from https to http.
    /// </summary>
    public static bool MaySendCredentials(Uri origin, Uri target)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(target);
        if (origin.Scheme == Uri.UriSchemeHttps && target.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        var (from, to) = (origin.IdnHost, target.IdnHost);
        return string.Equals(from, to, StringComparison.OrdinalIgnoreCase)
            || (origin.HostNameType == UriHostNameType.Dns && to.EndsWith("." + from, StringComparison.OrdinalIgnoreCase))
            || _multiHostDomains.Any(d => IsIn(from, d) && IsIn(to, d));
    }

    private static bool IsIn(string host, string domain) =>
        string.Equals(host, domain, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
}
