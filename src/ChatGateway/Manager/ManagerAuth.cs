using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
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

// Stateless session token: base64url("login|expiresUnix") + "." + base64url(HMAC-SHA256). The key is derived from the
// login, the password and Manager:Secret, so a new password invalidates old sessions. Sent as a bearer token or cookie.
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
        var payload = $"{o.Login}|{expires.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}";
        var body = Encoding.UTF8.GetBytes(payload);
        return (Base64Url.EncodeToString(body) + "." + Base64Url.EncodeToString(Sign(o, body)), expires);
    }

    public static bool Validate(ManagerOptions o, string? token, DateTimeOffset now)
    {
        if (!IsConfigured(o) || string.IsNullOrEmpty(token) || token.Split('.') is not [var payload, var signature])
        {
            return false;
        }

        try
        {
            var body = Base64Url.DecodeFromChars(payload);
            if (!CryptographicOperations.FixedTimeEquals(Sign(o, body), Base64Url.DecodeFromChars(signature)))
            {
                return false;
            }

            var parts = Encoding.UTF8.GetString(body).Split('|');
            return parts.Length == 2
                && parts[0] == o.Login
                && long.TryParse(parts[1], CultureInfo.InvariantCulture, out var exp)
                && DateTimeOffset.FromUnixTimeSeconds(exp) > now;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    // "Authorization: Bearer <token>" or the session cookie.
    public static string? Read(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return header["Bearer ".Length..].Trim();
        }

        return request.Cookies.TryGetValue(CookieName, out var cookie) ? cookie : null;
    }

    private static byte[] Sign(ManagerOptions o, byte[] body)
    {
        var key = SHA256.HashData(Encoding.UTF8.GetBytes($"manager-session\n{o.Login}\n{o.Password}\n{o.Secret}"));
        return HMACSHA256.HashData(key, body);
    }

    private static bool FixedEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));
}

// Guards /api/manager/* except login: 401 without a valid session.
public sealed class ManagerAuthFilter(IOptions<ManagerOptions> options, TimeProvider time) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (!ManagerAuth.Validate(options.Value, ManagerAuth.Read(http.Request), time.GetUtcNow()))
        {
            http.Response.Headers.WWWAuthenticate = "Bearer";
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Manager session required");
        }

        return await next(context);
    }
}
