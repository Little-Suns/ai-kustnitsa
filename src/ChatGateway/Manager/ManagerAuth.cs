using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ChatGateway.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ChatGateway.Manager;

public sealed class ManagerOptions
{
    public const string Section = "Manager";

    // One account for the cabinet. An empty password switches the manager API off (login answers 503).
    public string Login { get; set; } = "manager";

    public string Password { get; set; } = "";

    // Signature of manager messages in the chat when the reply does not name the manager.
    public string Name { get; set; } = "Менеджер";

    public int SessionHours { get; set; } = 12;

    // Optional extra key for session tokens; changing it (or the password) logs everybody out.
    public string Secret { get; set; } = "";

    // Secure flag of the session cookie. Not set — Secure everywhere but Development (the stand is behind HTTPS).
    // false only for a stand served over plain http on a non-localhost address; the cookie then travels unencrypted.
    public bool? SecureCookie { get; set; }
}

// Session token: base64url("login|expiresUnix|sessionId") + "." + base64url(HMAC-SHA256). The key is derived from the
// login, the password and Manager:Secret, so a new password invalidates old sessions. Logout puts the session id into
// gateway.revoked_manager_sessions until the token would expire. Travels only as an HttpOnly cookie: never in a body.
public static class ManagerAuth
{
    public const string CookieName = "manager_session";

    public static bool IsConfigured(ManagerOptions o) => !string.IsNullOrEmpty(o.Login) && !string.IsNullOrEmpty(o.Password);

    public static bool CheckCredentials(ManagerOptions o, string? login, string? password) =>
        IsConfigured(o)
        && FixedEquals(login ?? "", o.Login)
        && FixedEquals(password ?? "", o.Password);

    public static (string Token, DateTimeOffset ExpiresAt) Issue(ManagerOptions o, DateTimeOffset now)
    {
        var expires = now.AddHours(Math.Max(1, o.SessionHours));
        var sessionId = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
        var payload = $"{o.Login}|{expires.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}|{sessionId}";
        var body = Encoding.UTF8.GetBytes(payload);
        return (Base64Url.EncodeToString(body) + "." + Base64Url.EncodeToString(Sign(o, body)), expires);
    }

    // The session of a well-signed, unexpired token; null otherwise. Revocation is checked by the caller (database).
    public static ManagerSession? Validate(ManagerOptions o, string? token, DateTimeOffset now)
    {
        if (!IsConfigured(o) || string.IsNullOrEmpty(token) || token.Split('.') is not [var payload, var signature])
        {
            return null;
        }

        try
        {
            var body = Base64Url.DecodeFromChars(payload);
            if (!CryptographicOperations.FixedTimeEquals(Sign(o, body), Base64Url.DecodeFromChars(signature)))
            {
                return null;
            }

            return Encoding.UTF8.GetString(body).Split('|') is [var login, var exp, var sessionId]
                && login == o.Login
                && sessionId.Length > 0
                && long.TryParse(exp, CultureInfo.InvariantCulture, out var expUnix)
                && DateTimeOffset.FromUnixTimeSeconds(expUnix) is var expires
                && expires > now
                    ? new ManagerSession(sessionId, expires)
                    : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static string? Read(HttpRequest request) =>
        request.Cookies.TryGetValue(CookieName, out var cookie) ? cookie : null;

    private static byte[] Sign(ManagerOptions o, byte[] body)
    {
        var key = SHA256.HashData(Encoding.UTF8.GetBytes($"manager-session\n{o.Login}\n{o.Password}\n{o.Secret}"));
        return HMACSHA256.HashData(key, body);
    }

    private static bool FixedEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));
}

public sealed record ManagerSession(string Id, DateTimeOffset ExpiresAt);

// Guards /api/manager/* except login: 401 without a valid, not logged-out session.
public sealed class ManagerAuthFilter(IOptions<ManagerOptions> options, GatewayDbContext db, TimeProvider time) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var session = ManagerAuth.Validate(options.Value, ManagerAuth.Read(http.Request), time.GetUtcNow());
        if (session is null
            || await db.RevokedManagerSessions.AsNoTracking().AnyAsync(r => r.SessionId == session.Id, http.RequestAborted))
        {
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Manager session required");
        }

        return await next(context);
    }
}
