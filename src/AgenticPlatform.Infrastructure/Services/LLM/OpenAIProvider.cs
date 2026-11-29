using AgenticPlatform.Core.Enums;
using AgenticPlatform.Core.Models.LLM;

namespace AgenticPlatform.Infrastructure.Services.LLM;

public sealed class OpenAIProvider(IHttpClientFactory clients)
    : OpenAICompatibleProviderBase(clients, "OpenAI", "https://api.openai.com/v1")
{
    public override AIProvider Provider => AIProvider.OpenAI;
    protected override string MaxTokensParameter => "max_completion_tokens";
    protected override bool AllowCustomEndpoint => false;
    protected override string ClientName => "llm-byok";

    protected override Dictionary<string, object?> BuildPayload(LLMChatRequest request, bool stream)
    {
        var payload = base.BuildPayload(request, stream);
        payload.Remove("temperature");
        payload.Remove("top_p");
        return payload;
    }
}
