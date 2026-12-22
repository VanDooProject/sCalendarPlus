namespace SCalendarPlus.Application.CalDav;

/// <summary>Sign-in at an external CalDAV server.</summary>
public sealed record DavCredentials(string Username, string Password)
{
    /// <summary>Never prints the password.</summary>
    public override string ToString() => nameof(DavCredentials);
}

public sealed record DavRequest(string Method, Uri Url, string? Body = null, string ContentType = "application/xml", string? Depth = null, string? IfMatch = null, bool IfNoneMatchAny = false);

/// <param name="Url">The address that answered, after redirects.</param>
/// <param name="Body">Empty for unsuccessful answers.</param>
public sealed record DavResponse(int Status, Uri Url, string Body, string? ETag)
{
    public bool IsSuccess => Status is >= 200 and < 300;
}

/// <summary>
/// HTTP requests to external CalDAV servers: public hosts only, https only, bounded in size, redirects followed only
/// where the credentials may go.
/// </summary>
public interface IDavTransport
{
    /// <exception cref="RemoteCalendarUnreachableException">No usable answer.</exception>
    Task<DavResponse> SendAsync(DavCredentials credentials, DavRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Encrypts the passwords of <c>caldav_connections</c>.</summary>
public interface ICredentialProtector
{
    string Protect(string password);

    /// <returns>Null when it can no longer be read (the key is gone): the user must enter it again.</returns>
    string? Unprotect(string protectedPassword);
}
