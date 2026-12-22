using FirebaseAdmin.Auth;

namespace Rating.API.Middleware;

/// <summary>
/// Core login-only access guard addressing the Theory of Analysis risk ("open API").
/// Controlled via config key "Auth:RequireAuth" (false in local dev by default,
/// set to true in production once Firebase credentials are configured).
/// </summary>
public class AuthGuardMiddleware(
    RequestDelegate next,
    IConfiguration configuration,
    ILogger<AuthGuardMiddleware> logger)
{
    private static readonly string[] PublicPrefixes =
    [
        "/health",
        "/swagger",
        "/api/auth"
    ];

    public async Task InvokeAsync(HttpContext context)
    {
        var requireAuth = configuration.GetValue("Auth:RequireAuth", false);
        var path = context.Request.Path.Value ?? string.Empty;

        if (!requireAuth || path == "/" || PublicPrefixes.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
        {
            await next(context);
            return;
        }

        var authHeader = context.Request.Headers.Authorization.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(authHeader) || !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new { message = "Authentication required. Sign in to access this endpoint." });
            return;
        }

        var token = authHeader["Bearer ".Length..].Trim();
        try
        {
            var decoded = await FirebaseAuth.DefaultInstance.VerifyIdTokenAsync(token);
            context.Items["VerifiedUserId"] = decoded.Uid;
            if (decoded.Claims.TryGetValue("email", out var email))
            {
                context.Items["VerifiedEmail"] = email?.ToString();
            }
            await next(context);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Rejected invalid Bearer token for path {Path}", path);
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new { message = "Invalid or expired sign-in token." });
        }
    }
}
