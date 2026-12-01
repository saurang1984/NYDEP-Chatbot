using System.Threading.RateLimiting;
using NYCDEPChatbot.Core.Models;

namespace NYCDEPChatbot.Api.Infrastructure;

public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    /// <summary>Chat requests allowed per client per minute.</summary>
    public int PerClientPerMinute { get; set; } = 20;

    /// <summary>Total chat requests per minute across all clients (cost ceiling).</summary>
    public int GlobalPerMinute { get; set; } = 300;
}

public static class RateLimitingExtensions
{
    public const string ChatPolicy = "chat";

    /// <summary>
    /// Header the trusted Blazor front end sends with an opaque, hashed end-user key so that users behind the
    /// front end are limited individually. Spoofing it cannot exceed the global limit.
    /// </summary>
    public const string EndUserKeyHeader = "X-End-User-Key";

    public static IServiceCollection AddChatRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = configuration.GetSection(RateLimitingOptions.SectionName).Get<RateLimitingOptions>() ?? new RateLimitingOptions();

        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = async (context, ct) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter = ((int)retryAfter.TotalSeconds).ToString();
                }

                await context.HttpContext.Response.WriteAsJsonAsync(
                    new ApiError("rate-limited", "Too many requests. Please wait a moment and try again."), ct);
            };

            o.AddPolicy(ChatPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
                ClientKey(http),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = settings.PerClientPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));

            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
                http.Request.Path.StartsWithSegments("/api/chat")
                    ? RateLimitPartition.GetTokenBucketLimiter("global-chat", _ => new TokenBucketRateLimiterOptions
                    {
                        TokenLimit = settings.GlobalPerMinute,
                        TokensPerPeriod = settings.GlobalPerMinute,
                        ReplenishmentPeriod = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true,
                    })
                    : RateLimitPartition.GetNoLimiter("other"));
        });

        return services;
    }

    internal static string ClientKey(HttpContext http)
    {
        var ip = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var endUser = http.Request.Headers[EndUserKeyHeader].ToString();
        return endUser.Length is > 0 and <= 64 ? $"{ip}|{endUser}" : ip;
    }
}
