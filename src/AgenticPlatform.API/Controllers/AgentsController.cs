using AgenticPlatform.Core.Common;
using AgenticPlatform.Core.Constants;
using AgenticPlatform.Core.DTOs.Agents;
using AgenticPlatform.Core.Entities;
using AgenticPlatform.Core.Enums;
using AgenticPlatform.Core.Interfaces;
using AgenticPlatform.Core.Queries;
using AgenticPlatform.API.Realms;
using AgenticPlatform.API.Extensions;
using Asp.Versioning;
using AutoMapper;
using AutoMapper.QueryableExtensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgenticPlatform.API.Controllers;

[ApiController]
[ApiVersion(1.0)]
[Authorize(Roles = $"{ApplicationRoles.Admin},{ApplicationRoles.Developer},{ApplicationRoles.Viewer}")]
[Route("api/v{version:apiVersion}/agents")]
public sealed class AgentsController : ControllerBase
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IMapper _mapper;

    public AgentsController(IUnitOfWork unitOfWork, IMapper mapper)
    {
        _unitOfWork = unitOfWork;
        _mapper = mapper;
    }

    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(typeof(ApiResponse<PagedResult<AgentDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ApiResponse<PagedResult<AgentDto>>>> GetAgents(
        [FromQuery] AgentQueryParameters queryParameters,
        CancellationToken cancellationToken)
    {
        var realmId = RealmAccess.ResolveRealmId(this);
        if (!RealmAccess.CanAccessRealm(this, realmId))
        {
            return Forbid();
        }

        var query = _unitOfWork.Agents.Query()
            .AsNoTracking()
            .InRealm(realmId)
            .VisibleTo(User.GetUserId(), User.IsAdmin());

        if (!string.IsNullOrWhiteSpace(queryParameters.Name))
        {
            query = query.Where(agent => agent.Name.Contains(queryParameters.Name));
        }

        if (queryParameters.Status.HasValue)
        {
            query = query.Where(agent => agent.Status == queryParameters.Status.Value);
        }

        query = ApplySorting(query, queryParameters.SortBy, queryParameters.SortDirection);

        var totalCount = await query.CountAsync(cancellationToken);
        var agents = await query
            .Include(agent => agent.Tools)
            .Include(agent => agent.ContextDocuments)
            .Skip((queryParameters.PageNumber - 1) * queryParameters.PageSize)
            .Take(queryParameters.PageSize)
            .ToListAsync(cancellationToken);

        var result = new PagedResult<AgentDto>
        {
            Items = _mapper.Map<IReadOnlyList<AgentDto>>(agents),
            PageNumber = queryParameters.PageNumber,
            PageSize = queryParameters.PageSize,
            TotalCount = totalCount
        };

        return Ok(ApiResponse<PagedResult<AgentDto>>.Ok(result));
    }

    [HttpGet("{id:guid}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(typeof(ApiResponse<AgentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<AgentDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ApiResponse<AgentDto>>> GetAgent(Guid id, CancellationToken cancellationToken)
    {
        var agent = await _unitOfWork.Agents.Query()
            .VisibleTo(User.GetUserId(), User.IsAdmin())
            .Include(item => item.Tools)
            .Include(item => item.ContextDocuments)
            .FirstOrDefaultAsync(item => item.Id == id && item.RealmId == RealmAccess.ResolveRealmId(this), cancellationToken);
        if (agent is null)
        {
            return NotFound(ApiResponse<AgentDto>.Fail("Agent was not found."));
        }

        return Ok(ApiResponse<AgentDto>.Ok(_mapper.Map<AgentDto>(agent)));
    }

    [HttpPut("{id:guid}/context-documents")]
    [Authorize(Roles = $"{ApplicationRoles.Admin},{ApplicationRoles.Developer}")]
    [ProducesResponseType(typeof(ApiResponse<AgentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<AgentDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<AgentDto>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ApiResponse<AgentDto>>> SetAgentContextDocuments(
        Guid id,
        SetAgentContextDocumentsDto request,
        CancellationToken cancellationToken)
    {
        var agent = await _unitOfWork.Agents.Query()
            .Include(item => item.ContextDocuments)
            .FirstOrDefaultAsync(item => item.Id == id && item.RealmId == RealmAccess.ResolveRealmId(this), cancellationToken);

        if (agent is null)
        {
            return NotFound(ApiResponse<AgentDto>.Fail("Agent was not found."));
        }
        if (!User.CanModifyArtifact(agent.CreatedByUserId))
        {
            return Forbid();
        }

        var distinctDocumentIds = request.ContextDocumentIds.Distinct().ToArray();
        var documents = distinctDocumentIds.Length == 0
            ? new List<ContextDocument>()
            : await _unitOfWork.Repository<ContextDocument>().Query()
                .InRealm(agent.RealmId)
                .VisibleTo(User.GetUserId(), User.IsAdmin())
                .Where(document => distinctDocumentIds.Contains(document.Id))
                .ToListAsync(cancellationToken);

        if (documents.Count != distinctDocumentIds.Length)
        {
            return BadRequest(ApiResponse<AgentDto>.Fail("One or more selected context documents were not found."));
        }

        if (agent.Visibility == ArtifactVisibility.Realm
            && documents.Any(document => document.Visibility == ArtifactVisibility.Private))
        {
            return BadRequest(ApiResponse<AgentDto>.Fail("A realm-visible agent cannot use private context documents. Share the documents first or keep the agent private."));
        }

        agent.ContextDocuments.Clear();
        foreach (var document in documents)
        {
            agent.ContextDocuments.Add(document);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Ok(ApiResponse<AgentDto>.Ok(_mapper.Map<AgentDto>(agent), "Agent context documents updated successfully."));
    }

    [HttpPost]
    [Authorize(Roles = $"{ApplicationRoles.Admin},{ApplicationRoles.Developer}")]
    [ProducesResponseType(typeof(ApiResponse<AgentDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<AgentDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<AgentDto>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ApiResponse<AgentDto>>> CreateAgent(
        CreateAgentDto request,
        CancellationToken cancellationToken)
    {
        var realmId = RealmAccess.ResolveRealmId(this);
        if (!RealmAccess.CanAccessRealm(this, realmId))
        {
            return Forbid();
        }

        if (await _unitOfWork.Agents.AnyAsync(agent => agent.RealmId == realmId && agent.Name == request.Name, cancellationToken))
        {
            return Conflict(ApiResponse<AgentDto>.Fail("An agent with this name already exists."));
        }

        var agent = _mapper.Map<Agent>(request);
        agent.RealmId = realmId;
        agent.CreatedByUserId = User.GetUserId();
        agent.CreatedByDisplayName = User.GetDisplayName();
        await _unitOfWork.Agents.AddAsync(agent, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var dto = _mapper.Map<AgentDto>(agent);
        return CreatedAtAction(
            nameof(GetAgent),
            new { id = agent.Id, version = HttpContext.GetRequestedApiVersion()?.ToString() ?? "1.0" },
            ApiResponse<AgentDto>.Ok(dto, "Agent created successfully."));
    }

    [HttpPost("batch")]
    [Authorize(Roles = $"{ApplicationRoles.Admin},{ApplicationRoles.Developer}")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<AgentDto>>>> CreateBatch(
        List<AgentBatchItem> request, CancellationToken cancellationToken)
    {
        var realmId = RealmAccess.ResolveRealmId(this);
        if (!RealmAccess.CanAccessRealm(this, realmId))
        {
            return Forbid();
        }
        if (request.Count is < 1 or > 3 || request.Any(item => item is null || item.Agent is null))
        {
            return BadRequest(ApiResponse<IReadOnlyList<AgentDto>>.Fail("Submit between one and three agents."));
        }

        var names = request.Select(item => item.Agent.Name.Trim()).ToArray();
        if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length
            || await _unitOfWork.Agents.AnyAsync(agent => agent.RealmId == realmId && names.Contains(agent.Name), cancellationToken))
        {
            return Conflict(ApiResponse<IReadOnlyList<AgentDto>>.Fail("Choose distinct names that are not already in use."));
        }

        var validator = new AgenticPlatform.Core.Validators.Agents.CreateAgentDtoValidator();
        var result = new List<Agent>();
        foreach (var item in request)
        {
            item.Agent.Name = item.Agent.Name.Trim();
            var validation = await validator.ValidateAsync(item.Agent, cancellationToken);
            if (!validation.IsValid)
            {
                return BadRequest(ApiResponse<IReadOnlyList<AgentDto>>.Fail(
                    validation.Errors[0].ErrorMessage));
            }

            var ids = (item.ToolIds ?? []).Distinct().ToArray();
            if (ids.Length > 10)
            {
                return BadRequest(ApiResponse<IReadOnlyList<AgentDto>>.Fail("Select at most ten tools per agent."));
            }
            var tools = ids.Length == 0 ? [] : await _unitOfWork.Tools.Query().InRealm(realmId)
                .VisibleTo(User.GetUserId(), User.IsAdmin())
                .Where(tool => tool.IsEnabled && ids.Contains(tool.Id)).ToListAsync(cancellationToken);
            if (tools.Count != ids.Length || item.Agent.Visibility == ArtifactVisibility.Realm
                && tools.Any(tool => tool.Visibility == ArtifactVisibility.Private))
            {
                return BadRequest(ApiResponse<IReadOnlyList<AgentDto>>.Fail("A selected tool is unavailable to this agent."));
            }

            var agent = _mapper.Map<Agent>(item.Agent);
            agent.RealmId = realmId;
            agent.CreatedByUserId = User.GetUserId();
            agent.CreatedByDisplayName = User.GetDisplayName();
            agent.Tools = tools;
            result.Add(agent);
        }

        foreach (var agent in result)
        {
            await _unitOfWork.Agents.AddAsync(agent, cancellationToken);
        }
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            return Conflict(ApiResponse<IReadOnlyList<AgentDto>>.Fail("No agents were saved. Check for duplicate names or removed tools."));
        }
        return StatusCode(201, ApiResponse<IReadOnlyList<AgentDto>>.Ok(_mapper.Map<List<AgentDto>>(result)));
    }

    public sealed record AgentBatchItem(CreateAgentDto Agent, List<Guid>? ToolIds);

    [HttpPut("{id:guid}")]
    [Authorize(Roles = $"{ApplicationRoles.Admin},{ApplicationRoles.Developer}")]
    [ProducesResponseType(typeof(ApiResponse<AgentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<AgentDto>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<AgentDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<AgentDto>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ApiResponse<AgentDto>>> UpdateAgent(
        Guid id,
        UpdateAgentDto request,
        CancellationToken cancellationToken)
    {
        var agent = await _unitOfWork.Agents.Query()
            .Include(item => item.Tools)
            .Include(item => item.ContextDocuments)
            .Include(item => item.Workflows)
            .FirstOrDefaultAsync(item => item.Id == id && item.RealmId == RealmAccess.ResolveRealmId(this), cancellationToken);
        if (agent is null)
        {
            return NotFound(ApiResponse<AgentDto>.Fail("Agent was not found."));
        }
        if (!User.CanModifyArtifact(agent.CreatedByUserId))
        {
            return Forbid();
        }

        var nameConflict = await _unitOfWork.Agents.AnyAsync(
            existingAgent => existingAgent.RealmId == agent.RealmId && existingAgent.Id != id && existingAgent.Name == request.Name,
            cancellationToken);

        if (nameConflict)
        {
            return Conflict(ApiResponse<AgentDto>.Fail("Another agent with this name already exists."));
        }

        if (request.Visibility == ArtifactVisibility.Realm
            && (agent.Tools.Any(tool => tool.Visibility == ArtifactVisibility.Private)
                || agent.ContextDocuments.Any(document => document.Visibility == ArtifactVisibility.Private)))
        {
            return BadRequest(ApiResponse<AgentDto>.Fail("This agent uses private tools or context documents. Share those dependencies before making the agent visible to the User Realm."));
        }

        _mapper.Map(request, agent);
        _unitOfWork.Agents.Update(agent);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Ok(ApiResponse<AgentDto>.Ok(_mapper.Map<AgentDto>(agent), "Agent updated successfully."));
    }

    [HttpPut("{id:guid}/tools")]
    [Authorize(Roles = $"{ApplicationRoles.Admin},{ApplicationRoles.Developer}")]
    [ProducesResponseType(typeof(ApiResponse<AgentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<AgentDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<AgentDto>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ApiResponse<AgentDto>>> SetAgentTools(
        Guid id,
        SetAgentToolsDto request,
        CancellationToken cancellationToken)
    {
        var agent = await _unitOfWork.Agents.Query()
            .Include(item => item.Tools)
            .FirstOrDefaultAsync(item => item.Id == id && item.RealmId == RealmAccess.ResolveRealmId(this), cancellationToken);

        if (agent is null)
        {
            return NotFound(ApiResponse<AgentDto>.Fail("Agent was not found."));
        }
        if (!User.CanModifyArtifact(agent.CreatedByUserId))
        {
            return Forbid();
        }

        var distinctToolIds = request.ToolIds.Distinct().ToArray();
        var tools = distinctToolIds.Length == 0
            ? new List<Tool>()
            : await _unitOfWork.Tools.Query()
                .InRealm(agent.RealmId)
                .VisibleTo(User.GetUserId(), User.IsAdmin())
                .Where(tool => distinctToolIds.Contains(tool.Id))
                .ToListAsync(cancellationToken);

        if (tools.Count != distinctToolIds.Length)
        {
            return BadRequest(ApiResponse<AgentDto>.Fail("One or more selected tools were not found."));
        }

        if (agent.Visibility == ArtifactVisibility.Realm
            && tools.Any(tool => tool.Visibility == ArtifactVisibility.Private))
        {
            return BadRequest(ApiResponse<AgentDto>.Fail("A realm-visible agent cannot use private tools. Share the tools first or keep the agent private."));
        }

        agent.Tools.Clear();
        foreach (var tool in tools)
        {
            agent.Tools.Add(tool);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Ok(ApiResponse<AgentDto>.Ok(_mapper.Map<AgentDto>(agent), "Agent tools updated successfully."));
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = $"{ApplicationRoles.Admin},{ApplicationRoles.Developer}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> DeleteAgent(Guid id, CancellationToken cancellationToken)
    {
        var agent = await _unitOfWork.Agents.Query()
            .FirstOrDefaultAsync(item => item.Id == id && item.RealmId == RealmAccess.ResolveRealmId(this), cancellationToken);
        if (agent is null)
        {
            return NotFound(ApiResponse<object>.Fail("Agent was not found."));
        }
        if (!User.CanModifyArtifact(agent.CreatedByUserId))
        {
            return Forbid();
        }

        var workflowSteps = await _unitOfWork.Repository<WorkflowStep>()
            .Query()
            .Where(step => step.AgentId == id)
            .ToListAsync(cancellationToken);

        var executions = await _unitOfWork.Repository<Execution>()
            .Query()
            .Where(execution => execution.AgentId == id)
            .ToListAsync(cancellationToken);

        var executionIds = executions.Select(execution => execution.Id).ToArray();
        var executionLogs = executionIds.Length == 0
            ? new List<ExecutionLog>()
            : await _unitOfWork.Repository<ExecutionLog>()
                .Query()
                .Where(log => executionIds.Contains(log.ExecutionId))
                .ToListAsync(cancellationToken);

        var arenaEntries = await _unitOfWork.Repository<ArenaEntry>()
            .Query()
            .Where(entry => entry.AgentId == id)
            .ToListAsync(cancellationToken);
        var arenaEntryIds = arenaEntries.Select(entry => entry.Id).ToArray();
        var affectedChallenges = arenaEntryIds.Length == 0
            ? new List<ArenaChallenge>()
            : await _unitOfWork.Repository<ArenaChallenge>()
                .Query()
                .Where(challenge => challenge.WinnerEntryId.HasValue
                    && arenaEntryIds.Contains(challenge.WinnerEntryId.Value))
                .ToListAsync(cancellationToken);

        foreach (var challenge in affectedChallenges)
        {
            challenge.WinnerEntryId = null;
            challenge.JudgeSummary = "The winning entry was removed with its agent.";
        }

        _unitOfWork.Repository<ExecutionLog>().RemoveRange(executionLogs);
        _unitOfWork.Repository<Execution>().RemoveRange(executions);
        _unitOfWork.Repository<WorkflowStep>().RemoveRange(workflowSteps);
        _unitOfWork.Repository<ArenaEntry>().RemoveRange(arenaEntries);
        agent.Tools.Clear();
        agent.Workflows.Clear();
        _unitOfWork.Agents.Remove(agent);

        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            return Conflict(ApiResponse<object>.Fail("Agent cannot be deleted because it is still referenced by related records."));
        }

        return NoContent();
    }

    private static IQueryable<Agent> ApplySorting(
        IQueryable<Agent> query,
        string? sortBy,
        string? sortDirection)
    {
        var descending = string.Equals(sortDirection, "desc", StringComparison.OrdinalIgnoreCase);

        return sortBy?.Trim().ToLowerInvariant() switch
        {
            "name" => descending ? query.OrderByDescending(agent => agent.Name) : query.OrderBy(agent => agent.Name),
            "createdat" => descending
                ? query.OrderByDescending(agent => agent.CreatedAt)
                : query.OrderBy(agent => agent.CreatedAt),
            _ => query.OrderByDescending(agent => agent.CreatedAt)
        };
    }
}
