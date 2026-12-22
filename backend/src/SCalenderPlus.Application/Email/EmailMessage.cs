namespace SCalenderPlus.Application.Email;

/// <summary>A rendered email (plain text and HTML alternative) to one recipient.</summary>
/// <param name="FromName">Shown as the sender instead of the product's name; the address stays the instance's.</param>
/// <param name="ReplyTo">Where answers go; null: to the sender's address.</param>
public sealed record EmailMessage(string To, string? ToName, string Subject, string TextBody, string HtmlBody, string? FromName = null, string? ReplyTo = null);
