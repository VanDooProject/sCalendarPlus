using Npgsql;

namespace SCalenderPlus.Infrastructure.Persistence;

/// <summary>
/// Converts a <c>postgres://user:password@host:port/database?sslmode=…</c> URL, the form Coolify and most
/// hosting providers show, to an Npgsql connection string. Npgsql itself only accepts <c>Key=Value</c> pairs.
/// </summary>
internal static class PostgresUrl
{
    public static bool IsUrl(string value)
    {
        var trimmed = value.AsSpan().Trim();
        return trimmed.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase);
    }

    /// <exception cref="ArgumentException">Not a valid URL, or a query parameter Npgsql doesn't know.</exception>
    public static NpgsqlConnectionStringBuilder Parse(string url)
    {
        // The message must not contain the URL: it holds the password and ends up in the log.
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Host.Length == 0)
        {
            throw new ArgumentException("The database URL is malformed; percent-encode special characters in the password.", nameof(url));
        }

        var builder = new NpgsqlConnectionStringBuilder { Host = uri.IdnHost };
        if (uri.Port > 0)
        {
            builder.Port = uri.Port;
        }

        var database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
        if (database.Length > 0)
        {
            builder.Database = database;
        }

        var userInfo = uri.UserInfo.Split(':', 2);
        if (userInfo[0].Length > 0)
        {
            builder.Username = Uri.UnescapeDataString(userInfo[0]);
        }

        if (userInfo.Length == 2)
        {
            builder.Password = Uri.UnescapeDataString(userInfo[1]);
        }

        foreach (var parameter in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = parameter.Split('=', 2);
            var key = Uri.UnescapeDataString(pair[0]);
            var value = pair.Length == 2 ? Uri.UnescapeDataString(pair[1]) : string.Empty;
            if (key.Equals("sslmode", StringComparison.OrdinalIgnoreCase))
            {
                // libpq spells verify-ca and verify-full with a dash.
                builder["SSL Mode"] = value.Replace("-", string.Empty, StringComparison.Ordinal);
            }
            else
            {
                builder[key] = value;
            }
        }

        return builder;
    }
}
