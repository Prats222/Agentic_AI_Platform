using System.Net.Http.Headers;
using System.Text.Json;
using AgenticPlatform.Core.Enums;
using AgenticPlatform.Core.Models.LLM;

namespace AgenticPlatform.Infrastructure.Services.LLM;

public sealed class AnthropicProvider(IHttpClientFactory clients)
    : OpenAICompatibleProviderBase(clients, "Anthropic", "https://api.anthropic.com/v1")
{
    public override AIProvider Provider => AIProvider.Anthropic;
    protected override bool AllowCustomEndpoint => false;
    protected override string ClientName => "llm-byok";
    protected override string Route => "messages";

    protected override void SetAuthentication(HttpRequestMessage request, string apiKey)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Headers.Add("anthropic-version", "2026-10-21");
    }

    protected override Dictionary<string, object?> BuildPayload(LLMChatRequest request, bool stream) => new()
    {
        ["model"] = request.Model,
        ["max_tokens"] = request.MaxTokens,
        ["system"] = request.SystemPrompt,
        ["stream"] = stream,
        ["messages"] = request.Messages.Select(message => new { role = message.Role, content = message.Content }).ToArray()
    };

    protected override string TryReadCompletedContent(JsonElement root) =>
        root.TryGetProperty("content", out var blocks) && blocks.ValueKind == JsonValueKind.Array
            ? string.Concat(blocks.EnumerateArray().Select(ReadText))
            : string.Empty;

    protected override string TryReadDeltaContent(JsonElement root) =>
        root.TryGetProperty("type", out var type) && type.GetString() == "content_block_delta"
        && root.TryGetProperty("delta", out var delta) ? ReadText(delta) : string.Empty;

    private static string ReadText(JsonElement block) =>
        block.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String
            ? text.GetString() ?? string.Empty
            : string.Empty;
}
