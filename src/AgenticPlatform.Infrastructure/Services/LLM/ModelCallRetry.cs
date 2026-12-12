using System.Net;
using AgenticPlatform.Core.Interfaces;
using AgenticPlatform.Core.Models.LLM;

namespace AgenticPlatform.Infrastructure.Services.LLM;

internal static class ModelCallRetry
{
    private static readonly TimeSpan CallBudget = TimeSpan.FromSeconds(30);

    public static bool CanResume(Exception error) => error is LLMProviderException { StatusCode: HttpStatusCode.TooManyRequests }
        || IsTransient(error);

    public static async Task<(LLMChatResponse Response, bool Retried)> SendAsync(
        ILLMProvider provider, LLMChatRequest request, Action onRetry, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(CallBudget);

        TimeSpan retryDelay = default;
        try
        {
            return (await SendWithinBudgetAsync(provider, request, budget.Token, ct), false);
        }
        catch (Exception error) when (!budget.IsCancellationRequested && TryGetRetryDelay(error, out retryDelay))
        {
            onRetry();
            try
            {
                await Task.Delay(retryDelay, budget.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("The model call reached its execution time limit before it could retry.");
            }
            return (await SendWithinBudgetAsync(provider, request, budget.Token, ct), true);
        }
    }

    private static bool TryGetRetryDelay(Exception error, out TimeSpan delay)
    {
        if (error is LLMProviderException { StatusCode: HttpStatusCode.TooManyRequests, RetryAfter: { } reset }
            && reset >= TimeSpan.Zero && reset <= TimeSpan.FromSeconds(8))
        {
            delay = reset + TimeSpan.FromMilliseconds(250);
            return true;
        }

        delay = TimeSpan.FromMilliseconds(Random.Shared.Next(650, 1151));
        return IsTransient(error);
    }

    public static async Task<LLMChatResponse> ResumeAsync(ILLMProvider provider, LLMChatRequest request, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(CallBudget);
        return await SendWithinBudgetAsync(provider, request, budget.Token, ct);
    }

    private static async Task<LLMChatResponse> SendWithinBudgetAsync(
        ILLMProvider provider, LLMChatRequest request, CancellationToken deadline, CancellationToken caller)
    {
        try
        {
            return await provider.ChatAsync(request, deadline);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !caller.IsCancellationRequested)
        {
            throw new TimeoutException("The model call reached its execution time limit. Retry the model without rerunning tools.");
        }
    }

    private static bool IsTransient(Exception error) => error is OperationCanceledException or TimeoutException
        || error is HttpRequestException { StatusCode: null }
        || (error is LLMProviderException provider && IsTransientStatus(provider.StatusCode))
        || (error is HttpRequestException { StatusCode: { } status } && IsTransientStatus(status));

    private static bool IsTransientStatus(HttpStatusCode status) => status is HttpStatusCode.RequestTimeout
        or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
        or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
}
