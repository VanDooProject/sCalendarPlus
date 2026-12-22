using SCalendarPlus.Application.Configuration;
using SCalendarPlus.Application.Email;
using SCalendarPlus.Application.Telegram;

namespace SCalendarPlus.Application.Tests;

public sealed class TelegramHtmlTests
{
    [Fact]
    public void Renders_title_paragraphs_and_link_with_encoded_values() =>
        Assert.Equal(
            "<b>Löwen &amp; Co</b>\n\nOlga &lt;b&gt;\n\n<a href=\"https://app.example.test/x?a=1&amp;b=2\">Open</a>".Replace("ö", "&#246;", StringComparison.Ordinal),
            TelegramHtml.Render(new EmailTemplate(new BrandOptions(), "Löwen & Co", ["Olga <b>"], new EmailAction("Open", new Uri("https://app.example.test/x?a=1&b=2")))));

    [Fact]
    public void Long_text_is_cut_without_splitting_an_emoji_and_keeps_the_link()
    {
        // The cut would fall between the two halves of an emoji.
        var html = TelegramHtml.Render(new EmailTemplate(new BrandOptions(), "T", [string.Concat(Enumerable.Repeat("🦁", 3000)), "dropped"], new EmailAction("Open", new Uri("https://app.example.test/"))));

        var text = System.Net.WebUtility.HtmlDecode(html);
        Assert.InRange(text.Length, 3000, 4096);
        Assert.Contains("🦁…", text, StringComparison.Ordinal);
        Assert.DoesNotContain("dropped", text, StringComparison.Ordinal);
        Assert.DoesNotContain('\uFFFD', text);
        Assert.EndsWith("Open</a>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Webhook_secret_depends_on_the_token_and_uses_allowed_characters()
    {
        var secret = new TelegramOptions { BotToken = "1:a" }.WebhookSecret();

        Assert.Matches("^[A-Za-z0-9_-]{1,256}$", secret);
        Assert.Equal(secret, new TelegramOptions { BotToken = " 1:a " }.WebhookSecret());
        Assert.NotEqual(secret, new TelegramOptions { BotToken = "1:b" }.WebhookSecret());
    }
}
