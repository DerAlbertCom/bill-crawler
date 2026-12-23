using BillCrawler.Core.Shared.Ai;
using System.Text.Json;
using Anthropic;
using Anthropic.Models.Beta.Messages;
using Microsoft.Extensions.Options;

namespace BillCrawler.Infrastructure.Ai;

/// <summary>Claude via the official Anthropic SDK, with structured JSON output.</summary>
public sealed class AnthropicAiClient : IAiClient
{
    private readonly AnthropicClient _client;
    private readonly AiOptions _options;

    public AnthropicAiClient(IOptions<AiOptions> options)
    {
        _options = options.Value;
        // Without an explicit key the SDK resolves ANTHROPIC_API_KEY or an `ant auth login` profile.
        _client = string.IsNullOrWhiteSpace(_options.ApiKey) ? new AnthropicClient() : new AnthropicClient { ApiKey = _options.ApiKey };
    }

    public string Description => $"anthropic/{_options.Model}";

    public async Task<AiJsonResponse> CompleteJsonAsync(AiJsonRequest request, CancellationToken ct = default)
    {
        var schema = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(request.JsonSchema)
                     ?? throw new AiException("Invalid JSON schema.");

        var messages = request.Messages
            .Select(m => m.Role == AiRole.User
                ? (BetaMessageParam)new BetaUserMessageParam { Content = m.Text }
                : new BetaAssistantMessageParam { Content = m.Text })
            .ToList();

        var response = await _client.Beta.Messages.Create(new MessageCreateParams
        {
            Model = _options.Model,
            MaxTokens = _options.MaxTokens,
            System = request.SystemPrompt,
            Messages = messages,
            // If a safety classifier declines, the API re-serves the request with its recommended fallback model.
            Betas = ["server-side-fallback-2026-07-01"],
            Fallbacks = new Default(),
            OutputConfig = new BetaOutputConfig
            {
                Effort = ParseEffort(_options.Effort),
                Format = new BetaJsonOutputFormat { Schema = schema },
            },
        }, ct);

        if (response.StopReason == "refusal")
            throw new AiException(response.StopDetails is { } details && details.TryPickRefusal(out var refusal)
                ? $"Claude declined the request ({refusal.Category?.Raw() ?? "no category"}): {refusal.Explanation}"
                : "Claude declined the request.");
        if (response.StopReason == "max_tokens")
            throw new AiException($"Claude hit the output limit of {_options.MaxTokens} tokens; raise Ai:MaxTokens.");

        var json = string.Concat(response.Content
            .Select(b => b.TryPickText(out var text) ? text.Text : null)
            .Where(t => t is not null));

        return new AiJsonResponse(json, Description);
    }

    private static Effort ParseEffort(string value) => value.ToLowerInvariant() switch
    {
        "low" => Effort.Low,
        "medium" => Effort.Medium,
        "xhigh" => Effort.Xhigh,
        "max" => Effort.Max,
        _ => Effort.High,
    };
}
