using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace ChatGateway.Api;

public sealed class RateLimitSettings
{
    public const string Section = "RateLimits";

    // All /api requests from one IP (SSE reconnects and history included).
    public int RequestsPerIpPerMinute { get; set; } = 300;

    public int ConversationsPerIpPerMinute { get; set; } = 20;

    public int MessagesPerConversationPerMinute { get; set; } = 12;

    // Manager login attempts from one IP (password guessing).
    public int ManagerLoginsPerIpPerMinute { get; set; } = 10;
}

public static class RateLimitPolicies
{
    public const string CreateConversation = "create-conversation";
    public const string SendMessage = "send-message";
    public const string ManagerLogin = "manager-login";

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    // Behind a reverse proxy RemoteIpAddress is the client IP only if the proxy is in ForwardedHeaders:KnownNetworks (Program.cs).
    public static IServiceCollection AddGatewayRateLimiting(this IServiceCollection services, RateLimitSettings settings)
    {
        return services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                return ValueTask.CompletedTask;
            };

            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
                http.Request.Path.StartsWithSegments("/api")
                    ? FixedWindow("ip:" + ClientIp(http), settings.RequestsPerIpPerMinute)
                    : RateLimitPartition.GetNoLimiter("internal"));

            options.AddPolicy(CreateConversation, http =>
                FixedWindow("ip:" + ClientIp(http), settings.ConversationsPerIpPerMinute));

            options.AddPolicy(ManagerLogin, http =>
                FixedWindow("manager-login:" + ClientIp(http), settings.ManagerLoginsPerIpPerMinute));

            options.AddPolicy(SendMessage, http =>
                FixedWindow("conversation:" + http.Request.RouteValues["id"], settings.MessagesPerConversationPerMinute));
        });
    }

    private static string ClientIp(HttpContext http) => http.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static RateLimitPartition<string> FixedWindow(string key, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = Window,
            QueueLimit = 0,
        });
}
