using Microsoft.Extensions.Configuration;

namespace SCalendarPlus.Application.Email;

/// <summary>
/// Outgoing email (<c>Email__*</c>), read by api and worker. <see cref="Enabled"/> <c>false</c> is for demo and test
/// instances without SMTP: nothing is queued or sent, the worker needs no <c>Smtp__*</c> settings, every account
/// counts as verified (no confirmation step), invites work only as links (email invites answer
/// <c>409 email_disabled</c>) and password reset by email is unavailable (<c>409 email_disabled</c>).
/// Confirmation state is not written: switching email on later asks unconfirmed accounts to confirm as usual.
/// </summary>
public sealed class EmailOptions
{
    public const string SectionName = "Email";

    /// <summary>Default <c>true</c>.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Reads <see cref="Enabled"/> straight from configuration, for registrations made before options are built.</summary>
    public static bool IsEnabled(IConfiguration configuration) =>
        configuration.GetSection(SectionName).GetValue(nameof(Enabled), true);
}
