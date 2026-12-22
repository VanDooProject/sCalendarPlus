using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.WebImport;
using SCalendarPlus.Core.Entitlements;

namespace SCalendarPlus.Application.Tests.WebImport;

public sealed class ImportOptionsTests
{
    [Theory]
    [InlineData(LlmProvider.None, "", "", "", true)]
    [InlineData(LlmProvider.Anthropic, "key", "", "", true)]
    [InlineData(LlmProvider.Anthropic, "", "", "", false)]
    [InlineData(LlmProvider.OpenAiCompatible, "", "llama", "http://ollama:11434/v1", true)]
    [InlineData(LlmProvider.OpenAiCompatible, "", "", "http://ollama:11434/v1", false)]
    [InlineData(LlmProvider.OpenAiCompatible, "", "llama", "", false)]
    [InlineData(LlmProvider.Anthropic, "key", "", "file:///etc/passwd", false)]
    public void Providers_need_their_settings(LlmProvider provider, string key, string model, string baseUrl, bool valid)
    {
        var options = new LlmOptions { Provider = provider, ApiKey = key, Model = model, BaseUrl = baseUrl };

        Assert.Equal(valid, Validator.TryValidateObject(options, new ValidationContext(options), [], validateAllProperties: true));
    }

    [Theory]
    [InlineData("example.com", true)]
    [InlineData("www.Example.com", true)]
    [InlineData("other.org", true)]
    [InlineData("notexample.com", false)]
    public void Blocked_domains_include_their_subdomains(string host, bool blocked) =>
        Assert.Equal(blocked, new ImportOptions { BlockedDomains = "example.com, other.org" }.IsBlocked(host));

    [Fact]
    public void Plans_limit_imports_and_self_host_does_not()
    {
        var plans = new PlansOptions();

        Assert.False(plans.For(Plan.Free).Import.AutoPublish);
        Assert.Equal(1, plans.For(Plan.Free).Import.Sources);
        Assert.Null(plans.For(Plan.SelfHost).Import.LlmRunsPerMonth);
        Assert.True(plans.For(Plan.SelfHost).Import.AutoPublish);
    }

    [Theory]
    [InlineData("Sources", "-1")]
    [InlineData("MinIntervalHours", "0")]
    public void Impossible_import_limits_fail_on_start(string limit, string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["App:PublicBaseUrl"] = "https://app.example.com",
            [$"Plans:Pro:Import:{limit}"] = value,
        }).Build();
        using var provider = new ServiceCollection().AddApplication(configuration).BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());
    }
}
