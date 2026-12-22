using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;
using Microsoft.Extensions.Options;
using SCalenderPlus.Application.WebImport;

namespace SCalenderPlus.Infrastructure.WebImport;

/// <summary><c>Llm__Provider=None</c>: runs that need a model fail with a clear code.</summary>
internal sealed class UnconfiguredExtractor : ILlmExtractor
{
    public Task<ExtractionResult> ExtractAsync(ExtractionRequest request, CancellationToken cancellationToken = default) =>
        throw new ImportFailedException(ImportRunErrors.LlmNotConfigured, "No language model is configured.");
}

/// <summary>Claude, through the Anthropic API (or a compatible gateway at <c>Llm__BaseUrl</c>).</summary>
internal sealed class AnthropicExtractor : ILlmExtractor, IDisposable
{
    private readonly AnthropicClient client;
    private readonly LlmOptions options;

    public AnthropicExtractor(IOptions<LlmOptions> options)
        : this(options, null)
    {
    }

    internal AnthropicExtractor(IOptions<LlmOptions> options, HttpClient? http)
    {
        this.options = options.Value;
        var timeout = TimeSpan.FromSeconds(this.options.TimeoutSeconds);
        client = http is null
            ? new AnthropicClient { ApiKey = this.options.ApiKey, Timeout = timeout }
            : new AnthropicClient { ApiKey = this.options.ApiKey, Timeout = timeout, HttpClient = http };
        if (!string.IsNullOrEmpty(this.options.BaseUrl))
        {
            client = (AnthropicClient)client.WithOptions(o => o with { BaseUrl = this.options.BaseUrl });
        }
    }

    public void Dispose() => client.Dispose();

    public async Task<ExtractionResult> ExtractAsync(ExtractionRequest request, CancellationToken cancellationToken = default)
    {
        var model = string.IsNullOrWhiteSpace(options.Model) ? LlmOptions.DefaultAnthropicModel : options.Model;
        Message response;
        try
        {
            response = await client.Messages.Create(
                new MessageCreateParams
                {
                    Model = model,
                    MaxTokens = options.MaxOutputTokens,
                    System = new List<TextBlockParam> { new() { Text = ExtractionPrompt.System, CacheControl = new CacheControlEphemeral() } },
                    Messages = [new UserMessageParam { Content = ExtractionPrompt.UserMessage(request) }],
                    OutputConfig = new OutputConfig
                    {
                        Effort = Effort.Medium,
                        Format = new JsonOutputFormat { Schema = ExtractionPrompt.Schema().Deserialize<Dictionary<string, JsonElement>>()! },
                    },
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AnthropicException or HttpRequestException or JsonException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new ImportFailedException(ImportRunErrors.LlmFailed, "The language model cannot be reached or rejected the request.", ex);
        }

        // Also a refusal, a cut-off answer and an answer outside the schema end here.
        var stopReason = response.StopReason?.Raw();
        if (stopReason != "end_turn")
        {
            throw new ImportFailedException(ImportRunErrors.LlmFailed, $"The language model stopped early ({stopReason}).");
        }

        var text = response.Content.Select(b => b.Value).OfType<TextBlock>().LastOrDefault()?.Text ?? string.Empty;
        var (events, more) = ExtractionPrompt.Parse(text);
        var usage = response.Usage;
        return new ExtractionResult(
            events,
            more,
            model,
            usage.InputTokens + (usage.CacheReadInputTokens ?? 0) + (usage.CacheCreationInputTokens ?? 0),
            usage.OutputTokens);
    }
}

/// <summary>Any endpoint with the OpenAI chat completions API and JSON schema output (Ollama, vLLM, LiteLLM, …).</summary>
internal sealed class OpenAiCompatibleExtractor : ILlmExtractor, IDisposable
{
    private readonly HttpClient http;
    private readonly LlmOptions options;

    public OpenAiCompatibleExtractor(IOptions<LlmOptions> options)
        : this(options, new SocketsHttpHandler { AllowAutoRedirect = false })
    {
    }

    internal OpenAiCompatibleExtractor(IOptions<LlmOptions> options, HttpMessageHandler handler)
    {
        this.options = options.Value;
        http = new HttpClient(handler)
        {
            BaseAddress = new Uri(this.options.BaseUrl!.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(this.options.TimeoutSeconds),
        };
        if (!string.IsNullOrWhiteSpace(this.options.ApiKey))
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", this.options.ApiKey);
        }
    }

    public void Dispose() => http.Dispose();

    public async Task<ExtractionResult> ExtractAsync(ExtractionRequest request, CancellationToken cancellationToken = default)
    {
        static JsonObject Message(string role, string content) => new() { ["role"] = role, ["content"] = content };
        var body = new JsonObject
        {
            ["model"] = options.Model,
            ["max_tokens"] = options.MaxOutputTokens,
            ["messages"] = new JsonArray(Message("system", ExtractionPrompt.System), Message("user", ExtractionPrompt.UserMessage(request))),
            ["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject { ["name"] = "events", ["strict"] = true, ["schema"] = ExtractionPrompt.Schema() },
            },
        };

        Completion? answer;
        try
        {
            using var response = await http.PostAsJsonAsync("chat/completions", body, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            answer = await response.Content.ReadFromJsonAsync<Completion>(JsonSerializerOptions.Web, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new ImportFailedException(ImportRunErrors.LlmFailed, "The language model cannot be reached or rejected the request.", ex);
        }

        if (answer?.Choices is not [var choice, ..] || choice.Message?.Content is not { } text)
        {
            throw new ImportFailedException(ImportRunErrors.LlmFailed, "The language model gave no answer.");
        }

        // Some servers leave the reason out; a cut-off answer is invalid JSON anyway.
        if (choice.FinishReason is not (null or "stop"))
        {
            throw new ImportFailedException(ImportRunErrors.LlmFailed, $"The language model stopped early ({choice.FinishReason}).");
        }

        var (events, more) = ExtractionPrompt.Parse(text);
        return new ExtractionResult(events, more, options.Model!, answer.Usage?.PromptTokens ?? 0, answer.Usage?.CompletionTokens ?? 0);
    }

    private sealed record Completion(IReadOnlyList<Choice>? Choices, TokenUsage? Usage);

    private sealed record Choice(ChoiceMessage? Message, [property: System.Text.Json.Serialization.JsonPropertyName("finish_reason")] string? FinishReason);

    private sealed record ChoiceMessage(string? Content);

    private sealed record TokenUsage(
        [property: System.Text.Json.Serialization.JsonPropertyName("prompt_tokens")] long PromptTokens,
        [property: System.Text.Json.Serialization.JsonPropertyName("completion_tokens")] long CompletionTokens);
}
