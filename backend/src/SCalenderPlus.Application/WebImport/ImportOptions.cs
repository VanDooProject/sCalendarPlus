using System.ComponentModel.DataAnnotations;

namespace SCalenderPlus.Application.WebImport;

/// <summary>Import of events from web pages (<c>Import__*</c>, docs/architecture/llm-import.md).</summary>
public sealed class ImportOptions
{
    public const string SectionName = "Import";

    /// <summary>Global kill switch: <c>false</c> runs nothing (sources and waiting entries stay).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>How the fetcher identifies itself, also matched against robots.txt (its part before the slash).</summary>
    [Required]
    public string UserAgent { get; set; } = "sCalendarPlusBot/1.0";

    /// <summary>Domains (with their subdomains) that may not be imported, separated by commas.</summary>
    public string BlockedDomains { get; set; } = string.Empty;

    public bool IsBlocked(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return BlockedDomains.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(d => host.Equals(d, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + d, StringComparison.OrdinalIgnoreCase));
    }
}

public enum LlmProvider
{
    /// <summary>No language model: only pages with embedded schema.org events can be imported. Default.</summary>
    None,

    Anthropic,

    /// <summary>Any endpoint with the OpenAI chat completions API (Ollama, vLLM, LiteLLM, …).</summary>
    OpenAiCompatible,
}

/// <summary>The language model that reads events from web pages (<c>Llm__*</c>); used by the worker only.</summary>
public sealed class LlmOptions : IValidatableObject
{
    public const string SectionName = "Llm";
    public const string DefaultAnthropicModel = "claude-sonnet-5-6";

    public LlmProvider Provider { get; set; } = LlmProvider.None;

    /// <summary>Model id; optional for <see cref="LlmProvider.Anthropic"/> (<see cref="DefaultAnthropicModel"/>).</summary>
    public string? Model { get; set; }

    public string? ApiKey { get; set; }

    /// <summary>Base URL of the API, e.g. <c>http://ollama:11434/v1</c>; optional for <see cref="LlmProvider.Anthropic"/>.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>Longest page text sent to the model, in characters (about four per token).</summary>
    [Range(1_000, 2_000_000)]
    public int MaxInputCharacters { get; set; } = 120_000;

    [Range(1_000, 64_000)]
    public int MaxOutputTokens { get; set; } = 16_000;

    [Range(5, 900)]
    public int TimeoutSeconds { get; set; } = 300;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!string.IsNullOrEmpty(BaseUrl) && !(Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"))
        {
            yield return new ValidationResult("Llm:BaseUrl must be an absolute http(s) URL.", [nameof(BaseUrl)]);
        }

        if (Provider == LlmProvider.Anthropic && string.IsNullOrWhiteSpace(ApiKey))
        {
            yield return new ValidationResult("Llm:ApiKey is required with Llm:Provider=Anthropic.", [nameof(ApiKey)]);
        }

        if (Provider == LlmProvider.OpenAiCompatible && (string.IsNullOrWhiteSpace(BaseUrl) || string.IsNullOrWhiteSpace(Model)))
        {
            yield return new ValidationResult("Llm:BaseUrl and Llm:Model are required with Llm:Provider=OpenAiCompatible.", [nameof(BaseUrl), nameof(Model)]);
        }
    }
}
