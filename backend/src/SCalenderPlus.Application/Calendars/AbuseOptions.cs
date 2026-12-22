using System.ComponentModel.DataAnnotations;

namespace SCalenderPlus.Application.Calendars;

/// <summary>Abuse reports about embedded calendars (environment variables <c>Abuse__*</c>).</summary>
public sealed class AbuseOptions
{
    public const string SectionName = "Abuse";

    /// <summary>Gets an email for every report; empty = reports are only stored (<c>abuse_reports</c>).</summary>
    [RegularExpression(@"\S+@\S+")]
    public string? NotifyEmail { get; set; }
}
