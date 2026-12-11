using System.Security.Claims;
using AgenticPlatform.Core.Common;
using AgenticPlatform.Core.Constants;
using AgenticPlatform.Core.DTOs.Executions;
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
[Route("api/v{version:apiVersion}/executions")]
public sealed class ExecutionsController : ControllerBase
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IExecutionQueue _executionQueue;
    private readonly IMapper _mapper;

    public ExecutionsController(IUnitOfWork unitOfWork, IExecutionQueue executionQueue, IMapper mapper)
    {
        _unitOfWork = unitOfWork;
        _executionQueue = executionQueue;
        _mapper = mapper;
    }

    [HttpPost]
    [Authorize(Roles = $"{ApplicationRoles.Admin},{ApplicationRoles.Developer}")]
    [ProducesResponseType(typeof(ApiResponse<ExecutionDto>), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ApiResponse<ExecutionDto>), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<ExecutionDto>>> StartExecution(
        CreateExecutionDto request,
        CancellationToken cancellationToken)
    {
        var realmId = RealmAccess.ResolveRealmId(this);
        if (!RealmAccess.CanAccessRealm(this, realmId))
        {
            return Forbid();
        }

        var targetExists = request.TargetType == ExecutionTargetType.Agent
            ? await _unitOfWork.Agents.Query().InRealm(realmId).VisibleTo(User.GetUserId(), User.IsAdmin())
                .AnyAsync(agent => agent.Id == request.TargetId, cancellationToken)
            : await _unitOfWork.Workflows.Query().InRealm(realmId).VisibleTo(User.GetUserId(), User.IsAdmin())
                .AnyAsync(workflow => workflow.Id == request.TargetId, cancellationToken);

        if (!targetExists)
        {
            return NotFound(ApiResponse<ExecutionDto>.Fail("Execution target was not found."));
        }

        var execution = new Execution
        {
            TargetType = request.TargetType,
            RealmId = realmId,
            Status = ExecutionStatus.Pending,
            AgentId = request.TargetType == ExecutionTargetType.Agent ? request.TargetId : null,
            WorkflowId = request.TargetType == ExecutionTargetType.Workflow ? request.TargetId : null,
            TriggeredByUserId = GetCurrentUserId(),
            InputJson = request.InputJson
        };

        await _unitOfWork.Executions.AddAsync(execution, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        await _executionQueue.QueueAsync(execution.Id, cancellationToken);

        return AcceptedAtAction(
            nameof(GetExecution),
            new { id = execution.Id, version = HttpContext.GetRequestedApiVersion()?.ToString() ?? "1.0" },
            ApiResponse<ExecutionDto>.Ok(_mapper.Map<ExecutionDto>(execution), "Execution queued successfully."));
    }

    [HttpPost("{id:guid}/retry")]
    [Authorize(Roles = $"{ApplicationRoles.Admin},{ApplicationRoles.Developer}")]
    [ProducesResponseType(typeof(ApiResponse<ExecutionDto>), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ApiResponse<ExecutionDto>), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<ExecutionDto>>> RetryExecution(Guid id, CancellationToken cancellationToken)
    {
        var realmId = RealmAccess.ResolveRealmId(this);
        if (!RealmAccess.CanAccessRealm(this, realmId))
        {
            return Forbid();
        }

        var previousExecution = await _unitOfWork.Executions.GetByIdAsync(id, cancellationToken);
        if (previousExecution is null
            || previousExecution.RealmId != realmId
            || (!User.IsAdmin() && previousExecution.TriggeredByUserId != GetCurrentUserId()))
        {
            return NotFound(ApiResponse<ExecutionDto>.Fail("Execution was not found."));
        }

        if (previousExecution.Status != ExecutionStatus.Failed || previousExecution.ModelRetryStateJson is null)
        {
            return Conflict(ApiResponse<ExecutionDto>.Fail("No saved model request is available. Retry will not restart the execution or rerun its tools."));
        }

        var queued = await _unitOfWork.Executions.Query()
            .Where(execution => execution.Id == id && execution.Status == ExecutionStatus.Failed
                && execution.ModelRetryStateJson != null)
            .ExecuteUpdateAsync(update => update
                .SetProperty(execution => execution.Status, ExecutionStatus.Pending)
                .SetProperty(execution => execution.ErrorMessage, (string?)null)
                .SetProperty(execution => execution.CompletedAt, (DateTimeOffset?)null), cancellationToken);
        if (queued == 0)
        {
            return Conflict(ApiResponse<ExecutionDto>.Fail("This model retry is already queued."));
        }

        previousExecution.Status = ExecutionStatus.Pending;
        previousExecution.ErrorMessage = null;
        previousExecution.CompletedAt = null;
        await _executionQueue.QueueAsync(id, CancellationToken.None);

        return AcceptedAtAction(
            nameof(GetExecution),
            new { id, version = HttpContext.GetRequestedApiVersion()?.ToString() ?? "1.0" },
            ApiResponse<ExecutionDto>.Ok(_mapper.Map<ExecutionDto>(previousExecution), "Model retry queued successfully."));
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ApiResponse<ExecutionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ExecutionDto>), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<ExecutionDto>>> GetExecution(Guid id, CancellationToken cancellationToken)
    {
        var execution = await _unitOfWork.Executions.GetWithLogsAsync(id, cancellationToken);
        if (execution is null
            || execution.RealmId != RealmAccess.ResolveRealmId(this)
            || (!User.IsAdmin() && execution.TriggeredByUserId != GetCurrentUserId()))
        {
            return NotFound(ApiResponse<ExecutionDto>.Fail("Execution was not found."));
        }

        return Ok(ApiResponse<ExecutionDto>.Ok(_mapper.Map<ExecutionDto>(execution)));
    }

    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<PagedResult<ExecutionDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PagedResult<ExecutionDto>>>> GetExecutions(
        [FromQuery] ExecutionQueryParameters queryParameters,
        CancellationToken cancellationToken)
    {
        var realmId = RealmAccess.ResolveRealmId(this);
        if (!RealmAccess.CanAccessRealm(this, realmId))
        {
            return Forbid();
        }

        var query = _unitOfWork.Executions.Query()
            .AsNoTracking()
            .InRealm(realmId)
            .OrderByDescending(execution => execution.CreatedAt)
            .AsQueryable();

        if (!User.IsAdmin())
        {
            var userId = GetCurrentUserId();
            query = query.Where(execution => execution.TriggeredByUserId == userId);
        }

        if (queryParameters.Status.HasValue)
        {
            query = query.Where(execution => execution.Status == queryParameters.Status.Value);
        }

        if (queryParameters.TargetType.HasValue)
        {
            query = query.Where(execution => execution.TargetType == queryParameters.TargetType.Value);
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var executions = await query
            .Skip((queryParameters.PageNumber - 1) * queryParameters.PageSize)
            .Take(queryParameters.PageSize)
            .ProjectTo<ExecutionDto>(_mapper.ConfigurationProvider)
            .ToListAsync(cancellationToken);

        return Ok(ApiResponse<PagedResult<ExecutionDto>>.Ok(new PagedResult<ExecutionDto>
        {
            Items = executions,
            PageNumber = queryParameters.PageNumber,
            PageSize = queryParameters.PageSize,
            TotalCount = totalCount
        }));
    }

    private Guid? GetCurrentUserId()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(userId, out var parsedUserId) ? parsedUserId : null;
    }
}
