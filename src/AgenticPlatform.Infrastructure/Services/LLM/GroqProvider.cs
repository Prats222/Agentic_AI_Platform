using AgenticPlatform.Core.Enums;
using AgenticPlatform.Core.Models.LLM;

namespace AgenticPlatform.Infrastructure.Services.LLM;

public sealed class GroqProvider : OpenAICompatibleProviderBase
{
    public GroqProvider(IHttpClientFactory httpClientFactory)
        : base(httpClientFactory, "Groq", "https://api.groq.com/openai/v1")
    {
    }

    public override AIProvider Provider => AIProvider.Groq;

    protected override Dictionary<string, object?> BuildPayload(LLMChatRequest request, bool stream)
    {
        var payload = base.BuildPayload(request, stream);
        if (request.PreferLowReasoning && request.Model is "openai/gpt-oss-120b" or "openai/gpt-oss-20b")
        {
            payload["reasoning_effort"] = "low";
            payload["include_reasoning"] = false;
        }
        return payload;
    }
}
