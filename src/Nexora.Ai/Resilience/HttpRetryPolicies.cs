using System.Net;
using Polly;
using Polly.Retry;

namespace Nexora.Ai.Resilience;

/// <summary>
/// Shared Polly retry pipelines for transient HTTP errors and rate limits.
/// </summary>
internal static class HttpRetryPolicies
{
    public static ResiliencePipeline<HttpResponseMessage> CreateHttpRetryPipeline(int maxRetries = 2)
    {
        return new ResiliencePipelineBuilder<HttpResponseMessage>()
            .AddRetry(new RetryStrategyOptions<HttpResponseMessage>
            {
                MaxRetryAttempts = maxRetries,
                Delay = TimeSpan.FromMilliseconds(350),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                ShouldHandle = new PredicateBuilder<HttpResponseMessage>()
                    .Handle<HttpRequestException>()
                    .HandleResult(IsTransientStatus),
                OnRetry = args =>
                {
                    args.Outcome.Result?.Dispose();
                    return default;
                }
            })
            .Build();
    }

    private static bool IsTransientStatus(HttpResponseMessage response) =>
        response.StatusCode is HttpStatusCode.TooManyRequests
            or HttpStatusCode.RequestTimeout
            or HttpStatusCode.InternalServerError
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;
}
