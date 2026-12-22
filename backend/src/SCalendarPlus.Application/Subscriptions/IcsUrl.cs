using SCalendarPlus.Application.Common;
using SCalendarPlus.Core.Calendars;

namespace SCalendarPlus.Application.Subscriptions;

/// <summary>Rules for URLs of external calendars. Which addresses their hosts may have is checked when connecting.</summary>
public static class IcsUrl
{
    /// <summary>
    /// The URL to fetch: <c>webcal(s)://</c> means <c>https://</c>, the fragment is dropped. Throws
    /// <c>400 validation_failed</c> for anything else than an http(s) URL without credentials, and for this app's own feeds.
    /// </summary>
    public static Uri Parse(string? value, string publicBaseUrl, bool allowPrivateNetworks)
    {
        var text = value?.Trim() ?? string.Empty;
        foreach (var scheme in new[] { "webcal://", "webcals://" })
        {
            if (text.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                text = "https://" + text[scheme.Length..];
            }
        }

        if (text.Length > IcsSubscription.UrlMaxLength || !Uri.TryCreate(text, UriKind.Absolute, out var url) || !IsAllowed(url, allowPrivateNetworks))
        {
            throw Validation.Failed("url", "Use the https:// or webcal:// address of a calendar, without user name and password.");
        }

        if (string.Equals(url.IdnHost, new Uri(publicBaseUrl).IdnHost, StringComparison.OrdinalIgnoreCase)
            && Uri.UnescapeDataString(url.AbsolutePath).Contains("/ical/", StringComparison.OrdinalIgnoreCase))
        {
            throw Validation.Failed("url", "This is a calendar link of this app. Share the calendar instead of subscribing to it.");
        }

        var result = new Uri(url.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped));
        return result.AbsoluteUri.Length <= IcsSubscription.UrlMaxLength
            ? result
            : throw Validation.Failed("url", $"Use at most {IcsSubscription.UrlMaxLength} characters.");
    }

    public static bool IsAllowed(Uri url, bool allowPrivateNetworks)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.IsAbsoluteUri
            && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
            && url.UserInfo.Length == 0
            && url.Host.Length > 0
            && (allowPrivateNetworks || url.Port is 80 or 443);
    }
}
