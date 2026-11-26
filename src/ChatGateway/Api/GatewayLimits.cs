using ChatGateway.Conversations;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace ChatGateway.Api;

// Cost and abuse protection of the public API (docs/chat-api.md, «Ограничения»): agent turn limits, SSE limits,
// conversation tokens kept out of logs. Rate limits per IP/conversation are in RateLimitPolicies.
public static class GatewayLimits
{
    // Request logs of ASP.NET Core ("Request starting GET …?access_token=…") are written before any middleware runs.
    public const string MaxConcurrentConnectionsKey = "Kestrel:Limits:MaxConcurrentConnections";

    private const string RequestLogCategory = "Microsoft.AspNetCore.Hosting.Diagnostics";

    public static IHostApplicationBuilder AddGatewayLimits(this IHostApplicationBuilder builder)
    {
        builder.Services.Configure<TurnLimitOptions>(builder.Configuration.GetSection(TurnLimitOptions.Section));
        builder.Services.AddSingleton<AgentTurnSlots>();
        builder.Services.Configure<SseOptions>(builder.Configuration.GetSection(SseOptions.Section));
        builder.Services.AddSingleton<SseConnectionLimiter>();

        // Every open SSE stream holds a connection. The host does not bind Kestrel:Limits from configuration (see
        // AddServiceDefaults for MaxRequestBodySize), so this one is applied here.
        var maxConnections = builder.Configuration.GetValue<long?>(MaxConcurrentConnectionsKey);
        if (maxConnections is not null)
        {
            builder.Services.Configure<KestrelServerOptions>(o => o.Limits.MaxConcurrentConnections = maxConnections);
        }

        // EventSource cannot send headers, so its token comes as ?access_token=. The request line with it is never
        // logged (a code filter outranks Logging:LogLevel:Microsoft.AspNetCore=Information from configuration), and the
        // first middleware moves the token into the Authorization header so nothing later sees it in the URL.
        builder.Logging.AddFilter(RequestLogCategory, LogLevel.Warning);
        builder.Services.AddTransient<IStartupFilter, ConversationTokenQueryFilter>();
        return builder;
    }

    private sealed class ConversationTokenQueryFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((http, nextMiddleware) =>
            {
                ConversationToken.MoveQueryTokenToHeader(http.Request);
                return nextMiddleware(http);
            });
            next(app);
        };
    }
}
