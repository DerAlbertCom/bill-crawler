using BillCrawler.Core.Shared.Ai;
using System.ClientModel;
using Microsoft.Extensions.Options;
using OpenAI;
using OpenAI.Chat;

namespace BillCrawler.Infrastructure.Ai;

/// <summary>
/// Any OpenAI-compatible Chat Completions endpoint: OpenAI, OpenRouter (<c>https://openrouter.ai/api/v1</c>),
/// OpenCode Zen (<c>https://opencode.ai/zen/v1</c>), or a local server. Uses strict JSON-schema output.
/// </summary>
public sealed class OpenAiCompatibleAiClient : IAiClient
{
    private readonly ChatClient _client;
    private readonly AiOptions _options;

    public OpenAiCompatibleAiClient(IOptions<AiOptions> options)
    {
        _options = options.Value;
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
            throw new AiException("Ai:ApiKey is required for the OpenAICompatible provider.");

        var clientOptions = new OpenAIClientOptions();
        if (!string.IsNullOrWhiteSpace(_options.BaseUrl))
            clientOptions.Endpoint = new Uri(_options.BaseUrl);
        _client = new ChatClient(_options.Model, new ApiKeyCredential(_options.ApiKey), clientOptions);
    }

    public string Description =>
        $"{(string.IsNullOrWhiteSpace(_options.BaseUrl) ? "openai" : new Uri(_options.BaseUrl).Host)}/{_options.Model}";

    public async Task<AiJsonResponse> CompleteJsonAsync(AiJsonRequest request, CancellationToken ct = default)
    {
        var messages = new List<ChatMessage> { new SystemChatMessage(request.SystemPrompt) };
        messages.AddRange(request.Messages.Select(m => m.Role == AiRole.User
            ? (ChatMessage)new UserChatMessage(m.Text)
            : new AssistantChatMessage(m.Text)));

        ClientResult<ChatCompletion> completion;
        try
        {
            completion = await _client.CompleteChatAsync(messages, new ChatCompletionOptions
            {
                MaxOutputTokenCount = _options.MaxTokens,
                ResponseFormat = ChatResponseFormat.CreateJsonSchemaFormat(
                    request.SchemaName,
                    BinaryData.FromString(request.JsonSchema),
                    jsonSchemaIsStrict: true),
            }, ct);
        }
        catch (ClientResultException ex)
        {
            throw new AiException(ex.Status switch
            {
                401 or 403 => $"{Description}: the provider rejected Ai:ApiKey.",
                404 => $"{Description}: model '{_options.Model}' or endpoint not found. Check Ai:Model and Ai:BaseUrl.",
                429 => $"{Description}: rate limit reached; try again later.",
                0 => $"{Description}: could not reach the provider: {ex.Message}",
                _ => $"{Description}: provider error {ex.Status}: {ex.Message}",
            }, ex);
        }

        var result = completion.Value;
        if (result.FinishReason == ChatFinishReason.Length)
            throw new AiException($"The model hit the output limit of {_options.MaxTokens} tokens; raise Ai:MaxTokens.");
        if (result.FinishReason == ChatFinishReason.ContentFilter)
            throw new AiException("The provider's content filter blocked the response.");

        return new AiJsonResponse(string.Concat(result.Content.Select(p => p.Text)), Description);
    }
}
