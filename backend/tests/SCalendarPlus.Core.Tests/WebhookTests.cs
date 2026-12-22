using NodaTime;
using SCalendarPlus.Core.Webhooks;

namespace SCalendarPlus.Core.Tests;

public sealed class WebhookTests
{
    /// <summary>The test vector of docs/development/webhooks.md (computed with openssl).</summary>
    [Fact]
    public void Signature_matches_the_documented_example()
    {
        const string Body = """{"id":"0191","type":"ping"}""";
        Assert.Equal(
            "t=1767225600,v1=d172bd13c6da3d5c8ad2792b30be1cd69b475eb6c2f68bb8b4beb2ad4826317e",
            WebhookSignature.Create("whsec_test", Instant.FromUtc(2026, 1, 1, 0, 0), Body));
    }

    [Fact]
    public void Secrets_are_long_and_random()
    {
        var secret = WebhookSignature.NewSecret();
        Assert.Matches("^whsec_[0-9a-f]{64}$", secret);
        Assert.NotEqual(secret, WebhookSignature.NewSecret());
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(6, 32)]
    [InlineData(7, 60)]
    [InlineData(50, 60)]
    public void Failures_double_the_pause_up_to_an_hour(int failures, int minutes) =>
        Assert.Equal(Duration.FromMinutes(minutes), Webhook.Backoff(failures));
}
