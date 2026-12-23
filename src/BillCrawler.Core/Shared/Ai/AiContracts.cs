namespace BillCrawler.Core.Shared.Ai;

public enum AiProvider
{
    /// <summary>Claude via the official Anthropic SDK.</summary>
    Anthropic,

    /// <summary>Any OpenAI-compatible Chat Completions endpoint: OpenAI, OpenRouter, OpenCode Zen, local servers.</summary>
    OpenAICompatible,
}

public sealed class AiOptions
{
    public const string SectionName = "Ai";

    public AiProvider Provider { get; set; } = AiProvider.Anthropic;

    /// <summary>Model id, e.g. <c>claude-opus-5-5</c>, <c>gpt-5</c> or an OpenRouter id like <c>anthropic/claude-opus-5-5</c>.</summary>
    public string Model { get; set; } = "claude-opus-5-5";

    /// <summary>
    /// API key. Optional for Anthropic: without it the SDK uses <c>ANTHROPIC_API_KEY</c> or an <c>ant auth login</c> sign-in.
    /// Keep it in user secrets or an environment variable, never in appsettings.json.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>Endpoint for OpenAICompatible, e.g. <c>https://openrouter.ai/api/v1</c> or <c>https://opencode.ai/zen/v1</c>. Empty means api.openai.com.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>Anthropic only: thinking effort (low, medium, high, xhigh, max).</summary>
    public string Effort { get; set; } = "high";

    public int MaxTokens { get; set; } = 16000;
}

public enum AiRole
{
    User,
    Assistant,
}

public sealed record AiMessage(AiRole Role, string Text);

/// <summary>A request whose answer must be JSON matching <see cref="JsonSchema"/>.</summary>
public sealed record AiJsonRequest(
    string SystemPrompt,
    IReadOnlyList<AiMessage> Messages,
    string SchemaName,
    string JsonSchema);

public sealed record AiJsonResponse(string Json, string ModelDescription);

/// <summary>Provider-neutral access to an LLM. Slices depend on this, never on a provider SDK.</summary>
public interface IAiClient
{
    /// <summary>Describes provider and model, e.g. <c>anthropic/claude-opus-5-5</c>; stored with generated templates.</summary>
    string Description { get; }

    Task<AiJsonResponse> CompleteJsonAsync(AiJsonRequest request, CancellationToken ct = default);
}

public sealed class AiException(string message, Exception? inner = null) : Exception(message, inner);
