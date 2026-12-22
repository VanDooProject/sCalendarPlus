using System.Net;
using System.Text;
using SCalenderPlus.Application.Email;

namespace SCalenderPlus.Application.Telegram;

/// <summary>
/// Renders the content of an <see cref="EmailTemplate"/> as a Telegram message (HTML subset: bold title, paragraphs,
/// link). All values are encoded. Telegram allows 4096 characters after parsing; long paragraphs are cut.
/// </summary>
public static class TelegramHtml
{
    /// <summary>Budget for title and paragraphs, leaving room for separators and the link label.</summary>
    public const int MaxTextLength = 3500;

    public static string Render(EmailTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);

        var left = MaxTextLength;
        var html = new StringBuilder("<b>").Append(Encode(Take(template.Subject, ref left))).Append("</b>");
        foreach (var paragraph in template.Paragraphs)
        {
            if (left <= 0)
            {
                break;
            }

            html.Append("\n\n").Append(Encode(Take(paragraph, ref left)));
        }

        if (template.Action is { } action)
        {
            html.Append("\n\n<a href=\"").Append(Encode(action.Url.AbsoluteUri)).Append("\">").Append(Encode(action.Label)).Append("</a>");
        }

        return html.ToString();
    }

    public static string Encode(string value) => WebUtility.HtmlEncode(value);

    private static string Take(string text, ref int left)
    {
        if (text.Length <= left)
        {
            left -= text.Length;
            return text;
        }

        // Never cut a surrogate pair (emoji) in half: Telegram rejects invalid UTF-16.
        var length = Math.Max(0, left - 1);
        if (length > 0 && char.IsHighSurrogate(text[length - 1]))
        {
            length--;
        }

        left = 0;
        return text[..length] + "…";
    }
}
