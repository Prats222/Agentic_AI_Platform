using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using AgenticPlatform.Core.DTOs.AI;
using AgenticPlatform.Core.Enums;
using AgenticPlatform.Infrastructure.Data;
using AgenticPlatform.Infrastructure.Data.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;

namespace AgenticPlatform.Infrastructure.Services.LLM;

public sealed class ModelCatalogService(ApplicationDbContext db, IHttpClientFactory clients, IMemoryCache cache, IConfiguration configuration)
{
    public async Task<IReadOnlyList<LLMModelDto>> ListAsync(
        AIProvider provider, bool freeOnly, string? personalKey, CancellationToken ct)
    {
        var paid = provider is AIProvider.OpenAI or AIProvider.Anthropic;
        var cacheKey = (nameof(ModelCatalogService), provider, freeOnly);
        var useCache = !paid && string.IsNullOrWhiteSpace(personalKey);
        if (useCache && cache.TryGetValue<IReadOnlyList<LLMModelDto>>(cacheKey, out var cached) && cached is not null)
        {
            return cached;
        }

        var key = personalKey;
        var excluded = configuration.GetSection($"ModelCatalog:ExcludedModels:{provider}").GetChildren()
            .Select(item => item.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(key) && provider is AIProvider.Gemini or AIProvider.Groq)
        {
            var settings = await db.AISettings.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == AISettingsConfiguration.GlobalSettingsId, ct);
            key = settings is null ? null : AISettingsService.GetProviderApiKey(settings, provider);
        }

        var models = new List<(LLMModelDto Model, long Created)>();
        if (provider == AIProvider.OpenRouter)
        {
            models.Add((new LLMModelDto
            {
                Id = "openrouter/free", Name = "OpenRouter Auto Free", Provider = "OpenRouter", IsFree = true
            }, long.MaxValue));
        }
        if (provider != AIProvider.OpenRouter && provider != AIProvider.Cerebras && string.IsNullOrWhiteSpace(key))
        {
            return [];
        }

        var endpoint = provider switch
        {
            AIProvider.Gemini => "https://generativelanguage.googleapis.com/v1beta/models?pageSize=100",
            AIProvider.Groq => "https://api.groq.com/openai/v1/models",
            AIProvider.Cerebras => "https://api.cerebras.ai/public/v1/models",
            AIProvider.OpenRouter => "https://openrouter.ai/api/v1/models",
            AIProvider.OpenAI => "https://api.openai.com/v1/models",
            AIProvider.Anthropic => "https://api.anthropic.com/v1/models?limit=100",
            _ => throw new ArgumentOutOfRangeException(nameof(provider))
        };

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            if (provider == AIProvider.Gemini)
            {
                request.Headers.Add("x-goog-api-key", key!);
            }
            else if (provider == AIProvider.Anthropic)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                request.Headers.Add("anthropic-version", "2026-10-21");
            }
            else if (!string.IsNullOrWhiteSpace(key))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            }
            using var response = await clients.CreateClient("llm-catalog").SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            foreach (var item in document.RootElement.GetProperty(provider == AIProvider.Gemini ? "models" : "data").EnumerateArray())
            {
                var id = Read(item, provider == AIProvider.Gemini ? "name" : "id")?.Replace("models/", "");
                if (string.IsNullOrWhiteSpace(id) || excluded.Contains(id) || !IsChatModel(provider, item, id))
                {
                    continue;
                }
                var pricing = item.TryGetProperty("pricing", out var value) ? value : default;
                var promptPrice = Price(pricing, "prompt");
                var completionPrice = Price(pricing, "completion");
                var free = provider == AIProvider.OpenRouter && promptPrice == 0 && completionPrice == 0
                    && (id == "openrouter/free" || id.EndsWith(":free", StringComparison.Ordinal));
                if (provider == AIProvider.OpenRouter && freeOnly && !free)
                {
                    continue;
                }
                if (provider == AIProvider.Gemini && freeOnly && id is ("gemini-4-argon" or "gemini-4-carbon" or "gemini-4-neon"))
                {
                    continue;
                }
                models.Add((new LLMModelDto
                {
                    Id = id, Provider = provider.ToString(),
                    Name = Read(item, "display_name") ?? Read(item, "displayName") ?? Read(item, "name") ?? id,
                    IsFree = free, PromptPrice = promptPrice ?? 0, CompletionPrice = completionPrice ?? 0
                }, item.TryGetProperty("created", out var created) && created.ValueKind == JsonValueKind.Number
                    && created.TryGetInt64(out var timestamp) ? timestamp : 0));
            }
        }
        catch (Exception error) when (provider == AIProvider.OpenRouter && !ct.IsCancellationRequested &&
            error is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return [models[0].Model];
        }

        var result = models.OrderByDescending(entry => entry.Created)
            .ThenByDescending(entry => entry.Model.Id, StringComparer.OrdinalIgnoreCase)
            .Select(entry => entry.Model).DistinctBy(model => model.Id).ToArray();
        if (useCache && result.Length > 0)
        {
            cache.Set(cacheKey, result, TimeSpan.FromMinutes(10));
        }
        return result;
    }

    private static bool IsChatModel(AIProvider provider, JsonElement item, string id)
    {
        if (provider == AIProvider.Gemini)
        {
            return item.TryGetProperty("supportedGenerationMethods", out var methods)
                && methods.EnumerateArray().Any(method => method.GetString() == "generateContent")
                && !NonChat(id)
                && !id.Contains("nano-banana", StringComparison.OrdinalIgnoreCase)
                && !id.StartsWith("gemini-omni-", StringComparison.OrdinalIgnoreCase)
                && !id.StartsWith("lyria-", StringComparison.OrdinalIgnoreCase)
                && !id.StartsWith("antigravity-", StringComparison.OrdinalIgnoreCase)
                && !id.EndsWith("-customtools", StringComparison.OrdinalIgnoreCase)
                && id is not ("gemini-2.5-flash" or "gemini-2.5-pro" or "gemini-2.5-flash-lite");
        }
        if (provider == AIProvider.Groq && id.StartsWith("canopylabs/orpheus", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (provider == AIProvider.OpenRouter)
        {
            return item.TryGetProperty("architecture", out var architecture)
                && HasText(architecture, "input_modalities") && HasText(architecture, "output_modalities");
        }
        if (provider == AIProvider.OpenAI)
        {
            return (id.StartsWith("gpt-", StringComparison.Ordinal) || id.StartsWith("chatgpt-", StringComparison.Ordinal)
                || (id.Length > 1 && id[0] == 'o' && char.IsAsciiDigit(id[1]))) && !NonChat(id)
                && !id.Contains("codex", StringComparison.Ordinal)
                && !id.Contains("deep-research", StringComparison.Ordinal);
        }
        return !NonChat(id) && (!item.TryGetProperty("active", out var active) || active.ValueKind != JsonValueKind.False);
    }

    private static bool NonChat(string id) =>
        new[] { "audio", "whisper", "transcri", "tts", "speech", "realtime", "image", "embed", "robot", "guard", "moderation", "computer-use", "deep-research", "aqa" }
            .Any(fragment => id.Contains(fragment, StringComparison.OrdinalIgnoreCase));

    private static bool HasText(JsonElement architecture, string property) =>
        architecture.TryGetProperty(property, out var modalities)
        && modalities.EnumerateArray().Any(value => value.GetString() == "text");

    private static string? Read(JsonElement item, string property) =>
        item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static decimal? Price(JsonElement item, string property) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(property, out var value)
        && decimal.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var price) ? price : null;
}
