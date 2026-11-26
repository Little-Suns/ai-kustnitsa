using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using ChatGateway.Data;
using Microsoft.EntityFrameworkCore;

namespace ChatGateway.Conversations;

// Conversation access token: 256 random bits, base64url. Only its SHA-256 is stored.
public static class ConversationToken
{
    public const string QueryParameter = "access_token";

    public static string Generate() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    public static bool Matches(string token, byte[] hash) =>
        CryptographicOperations.FixedTimeEquals(Hash(token), hash);

    // ?access_token=<token> → "Authorization: Bearer <token>" (unless the header is already there), and the parameter is
    // removed from the query string: URLs end up in logs, traces and error pages, headers do not.
    public static void MoveQueryTokenToHeader(HttpRequest request)
    {
        if (!request.Query.TryGetValue(QueryParameter, out var token))
        {
            return;
        }

        if (string.IsNullOrEmpty(request.Headers.Authorization) && !string.IsNullOrEmpty(token))
        {
            request.Headers.Authorization = "Bearer " + token;
        }

        request.QueryString = QueryString.Create(request.Query
            .Where(p => !string.Equals(p.Key, QueryParameter, StringComparison.OrdinalIgnoreCase))
            .SelectMany(p => p.Value.Select(v => new KeyValuePair<string, string?>(p.Key, v))));
    }

    // "Authorization: Bearer <token>" or "?access_token=<token>" (EventSource cannot send headers).
    public static string? Read(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return header["Bearer ".Length..].Trim();
        }

        var query = request.Query[QueryParameter].ToString();
        return string.IsNullOrEmpty(query) ? null : query;
    }
}

// Guards /api/conversations/{id}/*: 404 for an unknown conversation, 401 for a missing or wrong token.
public sealed class ConversationAuthFilter(GatewayDbContext db) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (http.Request.RouteValues["id"] is not string raw || !Guid.TryParse(raw, out var id))
        {
            return Results.NotFound();
        }

        var hash = await db.Conversations.AsNoTracking()
            .Where(c => c.Id == id)
            .Select(c => c.TokenHash)
            .FirstOrDefaultAsync(http.RequestAborted);
        if (hash is null)
        {
            return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Conversation not found");
        }

        var token = ConversationToken.Read(http.Request);
        if (token is null || !ConversationToken.Matches(token, hash))
        {
            http.Response.Headers.WWWAuthenticate = "Bearer";
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid conversation token");
        }

        return await next(context);
    }
}
