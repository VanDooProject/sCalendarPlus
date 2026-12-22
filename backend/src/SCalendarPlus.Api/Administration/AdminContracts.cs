using System.ComponentModel.DataAnnotations;
using SCalendarPlus.Application.Administration;
using SCalendarPlus.Application.Bookings;
using SCalendarPlus.Core.Administration;

namespace SCalendarPlus.Api.Administration;

/// <param name="NewUsers">Accounts created in the last 7 days.</param>
public sealed record AdminOverviewResponse(int Users, int NewUsers, int SuspendedUsers, int OpenAbuseReports);

public sealed record AdminUserResponse(
    Guid Id,
    string Email,
    bool EmailVerified,
    string DisplayName,
    bool TwoFactorEnabled,
    bool IsAdmin,
    DateTimeOffset CreatedAt,
    DateTimeOffset? SuspendedAt,
    string? SuspensionReason)
{
    internal static AdminUserResponse From(AdminUser u) => new(
        u.Id, u.Email, u.EmailVerified, u.DisplayName, u.TwoFactorEnabled, u.IsAdmin, u.CreatedAt.ToDateTimeOffset(), u.SuspendedAt?.ToDateTimeOffset(), u.SuspensionReason);
}

public sealed record AdminUserListResponse(IReadOnlyList<AdminUserResponse> Items, string? NextCursor);

/// <summary>An account with numbers of what it owns (never contents).</summary>
/// <param name="Plan"><c>free</c>, <c>pro</c>, <c>team</c> or <c>selfhost</c>.</param>
public sealed record AdminUserDetailsResponse(AdminUserResponse User, string Plan, int Calendars, int OwnedGroups, int Memberships, int ActiveShareLinks);

public sealed record AdminOrganizationResponse(Guid Id, string Name, int MemberCount, int GroupCount, DateTimeOffset CreatedAt)
{
    internal static AdminOrganizationResponse From(AdminOrganization o) => new(o.Id, o.Name, o.MemberCount, o.GroupCount, o.CreatedAt.ToDateTimeOffset());
}

public sealed record AdminOrganizationListResponse(IReadOnlyList<AdminOrganizationResponse> Items, string? NextCursor);

public sealed record AdminOrganizationOwner(Guid Id, string Email, string DisplayName);

/// <param name="Plan"><c>free</c>, <c>team</c> or <c>selfhost</c>.</param>
public sealed record AdminOrganizationDetailsResponse(AdminOrganizationResponse Organization, string Plan, IReadOnlyList<AdminOrganizationOwner> Owners);

public sealed class SuspendUserRequest
{
    /// <summary>Kept with the account and in the audit log.</summary>
    [Required]
    [StringLength(AdminService.ReasonMaxLength, MinimumLength = 1)]
    public string Reason { get; init; } = string.Empty;
}

public sealed class CreateAbuseReportRequest
{
    /// <summary>The address of the shared calendar (<c>https</c> or <c>webcal</c>) or of the booking page.</summary>
    [Required]
    [MaxLength(2048)]
    public string Url { get; init; } = string.Empty;

    /// <summary><c>spam</c>, <c>phishing</c>, <c>illegal</c> or <c>other</c>.</summary>
    [Required]
    public string Reason { get; init; } = string.Empty;

    [StringLength(AbuseReport.DetailsMaxLength)]
    public string? Details { get; init; }

    /// <summary>For an answer; deleted when the report is resolved.</summary>
    [EmailAddress]
    [StringLength(AbuseReport.EmailMaxLength)]
    public string? Email { get; init; }
}

public sealed record AbuseReportCreator(Guid Id, string Email, string DisplayName);

/// <summary>The reported booking page; its address works only while the report says linkActive.</summary>
public sealed record AbuseReportBookingPage(Guid Id, string Title, string Url);

/// <param name="CalendarName">The shared calendar, or the one the booking page belongs to.</param>
/// <param name="LinkLabel">Label of the share link; null for booking pages.</param>
/// <param name="LinkActive">The share link or booking page still works.</param>
/// <param name="BookingPage">Null when the report is about a share link.</param>
/// <param name="Creator">Who created the link or page; null when the account is gone.</param>
/// <param name="Resolution"><c>dismissed</c> or <c>taken_down</c>; null while open.</param>
public sealed record AbuseReportResponse(
    Guid Id,
    string Reason,
    string? Details,
    string? ReporterEmail,
    DateTimeOffset CreatedAt,
    string CalendarName,
    string? LinkLabel,
    bool LinkActive,
    AbuseReportBookingPage? BookingPage,
    AbuseReportCreator? Creator,
    DateTimeOffset? ResolvedAt,
    string? Resolution,
    string? Note)
{
    internal static AbuseReportResponse From(AbuseReportView v, BookingEmails links) => new(
        v.Report.Id,
        Format(v.Report.Reason),
        v.Report.Details,
        v.Report.ReporterEmail,
        v.Report.CreatedAt.ToDateTimeOffset(),
        v.CalendarName,
        v.LinkLabel,
        v.LinkActive,
        v.BookingPage is { } p ? new AbuseReportBookingPage(p.Id, p.Title, links.PageLink(p.Slug).AbsoluteUri) : null,
        v.Creator is { } c ? new AbuseReportCreator(c.Id, c.Email, c.DisplayName) : null,
        v.Report.ResolvedAt?.ToDateTimeOffset(),
        v.Report.Resolution switch { AbuseResolution.Dismissed => "dismissed", AbuseResolution.TakenDown => "taken_down", _ => null },
        v.Report.Note);

    private static string Format(AbuseReason reason) => reason switch
    {
        AbuseReason.Spam => "spam",
        AbuseReason.Phishing => "phishing",
        AbuseReason.Illegal => "illegal",
        _ => "other",
    };
}

public sealed record AbuseReportListResponse(IReadOnlyList<AbuseReportResponse> Items, string? NextCursor);

public sealed class ResolveAbuseReportRequest
{
    /// <summary><c>dismissed</c> or <c>taken_down</c>.</summary>
    [Required]
    public string Resolution { get; init; } = string.Empty;

    /// <summary>Required for <c>taken_down</c>.</summary>
    [StringLength(AbuseReport.NoteMaxLength)]
    public string? Note { get; init; }
}

/// <param name="Locked">Set by the deployment (<c>Features__{key}</c>): can't be switched here.</param>
/// <param name="UpdatedAt">Last switch; null = never.</param>
public sealed record FeatureFlagResponse(string Key, bool Enabled, bool Locked, DateTimeOffset? UpdatedAt)
{
    internal static FeatureFlagResponse From(FeatureState f) => new(f.Key, f.Enabled, f.Locked, f.UpdatedAt?.ToDateTimeOffset());
}

public sealed record FeatureFlagListResponse(IReadOnlyList<FeatureFlagResponse> Items);

public sealed class SetFeatureFlagRequest
{
    [Required]
    public bool? Enabled { get; init; }
}
