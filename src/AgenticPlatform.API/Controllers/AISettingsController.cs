using AgenticPlatform.Core.Common;
using AgenticPlatform.Core.Constants;
using AgenticPlatform.Core.DTOs.AI;
using AgenticPlatform.Core.Interfaces;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using AgenticPlatform.Core.Enums;
using AgenticPlatform.Infrastructure.Services.LLM;
using System.Text.Json;

namespace AgenticPlatform.API.Controllers;

[ApiController]
[ApiVersion(1.0)]
[Authorize(Roles = $"{ApplicationRoles.Admin},{ApplicationRoles.Developer},{ApplicationRoles.Viewer}")]
[Route("api/v{version:apiVersion}/ai-settings")]
public sealed class AISettingsController : ControllerBase
{
    private readonly IAISettingsService _aiSettingsService;
    private readonly ModelCatalogService _modelCatalog;
    private readonly ILLMProviderFactory _llmProviderFactory;
    private readonly IWebSearchService _webSearchService;

    public AISettingsController(
        IAISettingsService aiSettingsService,
        ModelCatalogService modelCatalog,
        ILLMProviderFactory llmProviderFactory,
        IWebSearchService webSearchService)
    {
        _aiSettingsService = aiSettingsService;
        _modelCatalog = modelCatalog;
        _llmProviderFactory = llmProviderFactory;
        _webSearchService = webSearchService;
    }

    [HttpGet]
    [ResponseCache(Duration = 30, Location = ResponseCacheLocation.Any)]
    [ProducesResponseType(typeof(ApiResponse<AISettingsDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ApiResponse<AISettingsDto>>> GetGlobalSettings(CancellationToken cancellationToken)
    {
        var settings = await _aiSettingsService.GetGlobalSettingsAsync(cancellationToken);
        return Ok(ApiResponse<AISettingsDto>.Ok(settings));
    }

    [HttpPut]
    [Authorize(Roles = $"{ApplicationRoles.Admin},{ApplicationRoles.Developer}")]
    [ProducesResponseType(typeof(ApiResponse<AISettingsDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<AISettingsDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ApiResponse<AISettingsDto>>> UpdateGlobalSettings(
        UpdateAISettingsDto request,
        CancellationToken cancellationToken)
    {
        var settings = await _aiSettingsService.UpdateGlobalSettingsAsync(request, cancellationToken);
        return Ok(ApiResponse<AISettingsDto>.Ok(settings, "AI settings updated successfully."));
    }

    [HttpGet("agents/{agentId:guid}/resolved")]
    [ResponseCache(Duration = 30, Location = ResponseCacheLocation.Any)]
    [ProducesResponseType(typeof(ApiResponse<ResolvedAISettingsDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ResolvedAISettingsDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ApiResponse<ResolvedAISettingsDto>>> GetResolvedAgentSettings(
        Guid agentId,
        CancellationToken cancellationToken)
    {
        var settings = await _aiSettingsService.GetResolvedSettingsAsync(agentId, cancellationToken);
        if (settings is null)
        {
            return NotFound(ApiResponse<ResolvedAISettingsDto>.Fail("Agent was not found."));
        }

        return Ok(ApiResponse<ResolvedAISettingsDto>.Ok(settings));
    }

    [HttpGet("models")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<ActionResult<ApiResponse<IReadOnlyList<LLMModelDto>>>> GetModels(
        [FromQuery] AIProvider provider, CancellationToken cancellationToken, [FromQuery] bool freeOnly = true)
    {
        if (provider is not (AIProvider.Gemini or AIProvider.Groq or AIProvider.Cerebras or AIProvider.OpenRouter))
        {
            return Task.FromResult<ActionResult<ApiResponse<IReadOnlyList<LLMModelDto>>>>(BadRequest());
        }
        return ListModelsAsync(provider, freeOnly, null, cancellationToken);
    }

    [HttpPost("models/personal")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<ActionResult<ApiResponse<IReadOnlyList<LLMModelDto>>>> GetPersonalModels(
        PersonalModelCatalogRequest request, CancellationToken cancellationToken)
    {
        if (request.Provider is not (AIProvider.OpenAI or AIProvider.Anthropic or AIProvider.Gemini or AIProvider.Groq)
            || string.IsNullOrWhiteSpace(request.ApiKey) || request.ApiKey.Length > 4000)
        {
            return Task.FromResult<ActionResult<ApiResponse<IReadOnlyList<LLMModelDto>>>>(
                BadRequest(ApiResponse<IReadOnlyList<LLMModelDto>>.Fail("A valid provider and API key are required.")));
        }
        return ListModelsAsync(request.Provider, false, request.ApiKey.Trim(), cancellationToken);
    }

    private async Task<ActionResult<ApiResponse<IReadOnlyList<LLMModelDto>>>> ListModelsAsync(
        AIProvider provider, bool freeOnly, string? apiKey, CancellationToken ct)
    {
        try
        {
            var models = await _modelCatalog.ListAsync(provider, freeOnly, apiKey, ct);
            return Ok(ApiResponse<IReadOnlyList<LLMModelDto>>.Ok(models));
        }
        catch (HttpRequestException error) when (error.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            return BadRequest(ApiResponse<IReadOnlyList<LLMModelDto>>.Fail("The provider rejected the API key. Check the key and API project access."));
        }
        catch (Exception error) when (!ct.IsCancellationRequested &&
            error is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return StatusCode(503, ApiResponse<IReadOnlyList<LLMModelDto>>.Fail("The provider model catalog is temporarily unavailable."));
        }
    }

    public sealed record PersonalModelCatalogRequest(AIProvider Provider, string ApiKey);

    [HttpPost("test")]
    [Authorize(Roles = $"{ApplicationRoles.Admin},{ApplicationRoles.Developer}")]
    [ProducesResponseType(typeof(ApiResponse<TestLLMProviderResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<TestLLMProviderResultDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ApiResponse<TestLLMProviderResultDto>>> TestProvider(
        TestLLMProviderDto request,
        CancellationToken cancellationToken)
    {
        var chatRequest = await _aiSettingsService.BuildChatRequestAsync(
            request.AgentId,
            request.Prompt,
            cancellationToken);

        if (chatRequest is null)
        {
            return NotFound(ApiResponse<TestLLMProviderResultDto>.Fail("Agent was not found."));
        }

        var provider = _llmProviderFactory.GetProvider(chatRequest.Provider);
        var response = await provider.ChatAsync(chatRequest, cancellationToken);

        return Ok(ApiResponse<TestLLMProviderResultDto>.Ok(new TestLLMProviderResultDto
        {
            Provider = chatRequest.Provider,
            Model = chatRequest.Model,
            Content = response.Content,
            RawResponseJson = response.RawResponseJson
        }, "LLM provider test completed successfully."));
    }

    [HttpPost("chat")]
    [Authorize(Roles = $"{ApplicationRoles.Admin},{ApplicationRoles.Developer},{ApplicationRoles.Viewer}")]
    [ProducesResponseType(typeof(ApiResponse<TestLLMProviderResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ApiResponse<TestLLMProviderResultDto>>> Chat(
        DirectChatDto request,
        CancellationToken cancellationToken)
    {
        var prompt = request.Prompt;
        if (_webSearchService.ShouldSearch(prompt))
        {
            var searchResult = await _webSearchService.SearchAsync(prompt, cancellationToken);
            if (searchResult is not null)
            {
                request.Prompt = $"""
                {prompt}

                Current web context supplied by {searchResult.Provider}:
                {searchResult.Context}

                Use the current web context above when answering. Include source URLs where available. If it is insufficient, say what is missing.
                """;
            }
        }

        var chatRequest = await _aiSettingsService.BuildDirectChatRequestAsync(request, cancellationToken);
        var provider = _llmProviderFactory.GetProvider(chatRequest.Provider);
        var response = await provider.ChatAsync(chatRequest, cancellationToken);

        return Ok(ApiResponse<TestLLMProviderResultDto>.Ok(new TestLLMProviderResultDto
        {
            Provider = chatRequest.Provider,
            Model = chatRequest.Model,
            Content = response.Content,
            RawResponseJson = response.RawResponseJson
        }, "Chat completed successfully."));
    }
}
