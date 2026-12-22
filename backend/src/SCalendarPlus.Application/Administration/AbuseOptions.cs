using System.ComponentModel.DataAnnotations;

namespace SCalendarPlus.Application.Administration;

/// <summary>Abuse reports (<c>Abuse__*</c>).</summary>
public sealed class AbuseOptions : IValidatableObject
{
    public const string SectionName = "Abuse";

    /// <summary>Gets an email when a share link is reported; empty = nobody. Needs email on the instance.</summary>
    public string? NotifyEmail { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!string.IsNullOrWhiteSpace(NotifyEmail) && !new EmailAddressAttribute().IsValid(NotifyEmail.Trim()))
        {
            yield return new ValidationResult($"{SectionName}:{nameof(NotifyEmail)} must be an email address.", [nameof(NotifyEmail)]);
        }
    }
}
