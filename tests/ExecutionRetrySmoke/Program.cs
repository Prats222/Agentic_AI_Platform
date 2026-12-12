// Run with dotnet run --project tests/ExecutionRetrySmoke on a machine with SQL Server LocalDB.
using System.Net;
using System.Text;
using System.Text.Json;
using AgenticPlatform.Core.Constants;
using AgenticPlatform.Core.Entities;
using AgenticPlatform.Core.Enums;
using AgenticPlatform.Core.Interfaces;
using AgenticPlatform.Core.Models.LLM;
using AgenticPlatform.Core.Models.Tools;
using AgenticPlatform.Infrastructure.Data;
using AgenticPlatform.Infrastructure.Services;
using AgenticPlatform.Infrastructure.Services.LLM;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

var realm = ApplicationRealms.UserRealmId;
var name = $"PratsPilot_ExecutionRetrySmoke_{Guid.NewGuid():N}";
var options = new DbContextOptionsBuilder<ApplicationDbContext>()
    .UseSqlServer($@"Server=(localdb)\MSSQLLocalDB;Database={name};Integrated Security=True;TrustServerCertificate=True").Options;
await using var setup = new ApplicationDbContext(options);
await setup.Database.EnsureCreatedAsync();
try
{
    var prepare = new Tool { RealmId = realm, Name = "Prepare", Category = "PythonScript" };
    var jira = new Tool { RealmId = realm, Name = "Read Jira issue", Category = "PythonScript" };
    var publish = new Tool { RealmId = realm, Name = "Publish result", Category = "PythonScript" };
    var agent = new Agent { RealmId = realm, Name = "Jira analyst", ModelProvider = "Gemini", ModelName = "test-model",
        UseGlobalAISettings = false, AIProvider = AIProvider.Gemini, AIModel = "test-model", AIApiKey = "fixture-key-never-persist" };
    agent.Tools.Add(jira);
    var workflow = new Workflow { RealmId = realm, Name = "Jira recovery test", Steps =
    [
        new() { Name = "Prepare", Order = 1, StepType = WorkflowStepType.Tool, ToolId = prepare.Id },
        new() { Name = "Analyze", Order = 2, StepType = WorkflowStepType.Agent, AgentId = agent.Id },
        new() { Name = "Review", Order = 3, StepType = WorkflowStepType.HumanApproval },
        new() { Name = "Publish", Order = 4, StepType = WorkflowStepType.Tool, ToolId = publish.Id }
    ] };
    setup.AddRange(prepare, jira, publish, agent, workflow);
    await setup.SaveChangesAsync();

    var requestTool = JsonSerializer.Serialize(new { toolId = jira.Id, arguments = new { issue = "SCRUM-8" } });
    var toolService = new FixtureTools(prepare.Id, jira.Id);

    var automatic = await NewExecution();
    await Run(automatic, new FixtureProvider(requestTool, "503", "test-script"));
    Check(toolService.Count(prepare.Id) == 1 && toolService.Count(jira.Id) == 1, "automatic retry replayed a tool");
    Check((await Load(automatic)).Status == ExecutionStatus.WaitingForApproval, "automatic retry did not reach approval");
    await Approve(automatic);
    await Run(automatic, new FixtureProvider());
    Check(toolService.Count(prepare.Id) == 1 && toolService.Count(jira.Id) == 1 && toolService.Count(publish.Id) == 1,
        "approval replayed a completed tool or failed to run the later step");
    Check((await Load(automatic)).Status == ExecutionStatus.Completed, "workflow did not complete after approval");

    var manual = await NewExecution();
    var failing = new FixtureProvider(requestTool, "503", "503");
    await Run(manual, failing);
    var failed = await Load(manual);
    Check(failed.Status == ExecutionStatus.Failed && failed.ModelRetryStateJson is not null, "model checkpoint was not saved");
    Check(!failed.ModelRetryStateJson!.Contains("fixture-key-never-persist"), "credential was persisted");
    Check(failing.Requests[1] == failing.Requests[2], "automatic retry changed the original model request");
    Check(failing.Requests[1].Contains("JIRA_FIXTURE_RESULT"), "tool output was not passed to the model");
    await QueueModelRetry(manual);
    var resumed = new FixtureProvider("test-script");
    await Run(manual, resumed);
    Check(resumed.Requests.Single() == failing.Requests[1], "manual retry did not reuse the exact model context");
    Check(toolService.Count(prepare.Id) == 2 && toolService.Count(jira.Id) == 2, "manual retry replayed a tool");
    var waiting = await Load(manual);
    Check(waiting.Status == ExecutionStatus.WaitingForApproval && waiting.ModelRetryStateJson is null,
        "model checkpoint was not cleared after recovery");
    await Approve(manual);
    await Run(manual, new FixtureProvider());
    Check(toolService.Count(jira.Id) == 2 && toolService.Count(publish.Id) == 2, "post-retry approval replayed a tool");

    var limited = await NewExecution();
    var quota = new FixtureProvider(requestTool, "429");
    await Run(limited, quota);
    Check(quota.Requests.Count == 2 && (await Load(limited)).ModelRetryStateJson is not null, "429 should not auto-retry");
    await QueueModelRetry(limited);
    await Run(limited, new FixtureProvider(requestTool));
    Check(toolService.Count(jira.Id) == 3 && (await Load(limited)).Status == ExecutionStatus.Failed,
        "manual retry executed a tool requested by the model");

    var invalid = await NewExecution();
    var badKey = new FixtureProvider("401");
    await Run(invalid, badKey);
    Check(badKey.Requests.Count == 1 && (await Load(invalid)).ModelRetryStateJson is null, "401 should not be retried");

    var shortLimit = await NewExecution();
    var throttle = new FixtureProvider(requestTool, "short-429", "test-script");
    await Run(shortLimit, throttle);
    Check(throttle.Requests.Count == 3 && toolService.Count(jira.Id) == 4
        && (await Load(shortLimit)).Status == ExecutionStatus.WaitingForApproval, "short provider cooldown did not resume safely");

    using var transport = new FixtureTransport();
    var groq = new GroqProvider(transport);
    var request = new LLMChatRequest { Model = "openai/gpt-oss-120b", ApiKey = "fixture", MaxTokens = 2048,
        PreferLowReasoning = true, Messages = [new() { Role = "user", Content = "Reply OK" }] };
    await groq.ChatAsync(request);
    using var payload = JsonDocument.Parse(transport.Payload!);
    Check(payload.RootElement.GetProperty("reasoning_effort").GetString() == "low", "GPT OSS workflow reasoning was not lowered");
    Check(!payload.RootElement.GetProperty("include_reasoning").GetBoolean(), "GPT OSS exposed reasoning unnecessarily");
    request.Model = "allam-2-7b";
    await groq.ChatAsync(request);
    using var otherPayload = JsonDocument.Parse(transport.Payload!);
    Check(!otherPayload.RootElement.TryGetProperty("reasoning_effort", out _), "Unsupported model received a reasoning setting");
    Console.WriteLine("PASS: automatic and durable retry, exact Jira context, approval resume, no repeated tools, provider errors, and Groq-only reasoning settings.");

    async Task<Guid> NewExecution()
    {
        var execution = new Execution { RealmId = realm, TargetType = ExecutionTargetType.Workflow,
            WorkflowId = workflow.Id, InputJson = """{"prompt":"Generate tests for the issue"}""" };
        setup.Executions.Add(execution);
        await setup.SaveChangesAsync();
        setup.ChangeTracker.Clear();
        return execution.Id;
    }

    async Task Run(Guid id, FixtureProvider provider)
    {
        await using var db = new ApplicationDbContext(options);
        var service = new ExecutionService(db, new AISettingsService(db), provider, toolService,
            NullLogger<ExecutionService>.Instance);
        await service.RunExecutionAsync(id);
    }

    Task<Execution> Load(Guid id) => setup.Executions.AsNoTracking().SingleAsync(execution => execution.Id == id);

    async Task QueueModelRetry(Guid id) => await setup.Executions.Where(execution => execution.Id == id
        && execution.Status == ExecutionStatus.Failed && execution.ModelRetryStateJson != null)
        .ExecuteUpdateAsync(update => update.SetProperty(execution => execution.Status, ExecutionStatus.Pending));

    async Task Approve(Guid id)
    {
        await setup.HumanApprovalRequests.Where(approval => approval.ExecutionId == id)
            .ExecuteUpdateAsync(update => update.SetProperty(approval => approval.IsApproved, true));
        await setup.Executions.Where(execution => execution.Id == id)
            .ExecuteUpdateAsync(update => update.SetProperty(execution => execution.Status, ExecutionStatus.Pending));
    }
}
finally
{
    await setup.Database.EnsureDeletedAsync();
}

static void Check(bool condition, string error)
{
    if (!condition) throw new InvalidOperationException(error);
}

sealed class FixtureProvider(params string[] replies) : ILLMProvider, ILLMProviderFactory
{
    public AIProvider Provider => AIProvider.Gemini;
    public List<string> Requests { get; } = [];
    public ILLMProvider GetProvider(AIProvider provider) => this;
    public Task<LLMChatResponse> ChatAsync(LLMChatRequest request, CancellationToken ct)
    {
        Requests.Add(JsonSerializer.Serialize(new { request.Messages, request.Model, request.SystemPrompt }));
        var reply = replies[Requests.Count - 1];
        if (reply == "short-429")
            return Task.FromException<LLMChatResponse>(new LLMProviderException("Groq", HttpStatusCode.TooManyRequests,
                "Fixture cooldown", TimeSpan.FromMilliseconds(50)));
        return int.TryParse(reply, out var status)
            ? Task.FromException<LLMChatResponse>(new LLMProviderException("Gemini", (HttpStatusCode)status, "Fixture error"))
            : Task.FromResult(new LLMChatResponse { Content = reply });
    }
    public IAsyncEnumerable<LLMStreamChunk> StreamChatAsync(LLMChatRequest request, CancellationToken ct) =>
        throw new NotSupportedException();
}

sealed class FixtureTools(Guid prepareId, Guid jiraId) : IToolExecutionService
{
    private readonly Dictionary<Guid, int> _calls = [];
    public int Count(Guid id) => _calls.GetValueOrDefault(id);
    public Task<ToolExecutionResult?> ExecuteAsync(Guid id, string input, CancellationToken ct)
    {
        _calls[id] = Count(id) + 1;
        return Task.FromResult<ToolExecutionResult?>(new()
        {
            ToolId = id, Succeeded = true,
            ResultJson = id == prepareId ? """{"prompt":"Analyze SCRUM-8"}"""
                : id == jiraId ? """{"summary":"JIRA_FIXTURE_RESULT"}""" : """{"published":true}"""
        });
    }
}

sealed class FixtureTransport : HttpMessageHandler, IHttpClientFactory
{
    public string? Payload { get; private set; }
    public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Payload = await request.Content!.ReadAsStringAsync(ct);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"choices":[{"message":{"content":"OK"}}]}""", Encoding.UTF8, "application/json")
        };
    }
}
