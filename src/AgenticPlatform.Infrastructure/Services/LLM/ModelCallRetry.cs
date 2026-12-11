using System.Net;
using AgenticPlatform.Core.Interfaces;
using AgenticPlatform.Core.Models.LLM;

namespace AgenticPlatform.Infrastructure.Services.LLM;

internal static class ModelCallRetry
{
    public static bool CanResume(Exception error) => error is LLMProviderException { StatusCode: HttpStatusCode.TooManyRequests }
        || IsTransient(error);

    public static async Task<(LLMChatResponse Response, bool Retried)> SendAsync(
        ILLMProvider provider, LLMChatRequest request, Action onRetry, CancellationToken ct)
    {
        try
        {
            return (await provider.ChatAsync(request, ct), false);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && IsTransient(error))
        {
            onRetry();
            await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(650, 1151)), ct);
            using var retryDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            retryDeadline.CancelAfter(TimeSpan.FromSeconds(25));
            return (await provider.ChatAsync(request, retryDeadline.Token), true);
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
