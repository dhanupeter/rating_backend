using System.Security.Cryptography;
using System.Text;
using Rating.API.Services;

namespace Rating.API.Middleware;

/// <summary>
/// Protects /swagger and /swagger/* behind an Email OTP login gate.
/// Only allows emails configured in SwaggerAuth:AllowedEmails (default: admin@connectnexa.in).
/// Issues an HttpOnly signed session cookie valid for 30 minutes.
/// </summary>
public class SwaggerOtpGateMiddleware(
    RequestDelegate next,
    IConfiguration configuration,
    IEmailOtpService otpService,
    IBigQueryWriter bq)
{
    private const string CookieName = "rr_swagger_auth";
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(30);
    private static readonly string SigningSecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private string[] AllowedEmails =>
        configuration.GetSection("SwaggerAuth:AllowedEmails").Get<string[]>() is { Length: > 0 } list
            ? list
            : ["admin@connectnexa.in"];

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        if (!path.StartsWith("/swagger", StringComparison.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }

        // Handle OTP gate endpoints
        if (path.Equals("/swagger-login", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.WriteAsync(LoginHtml());
            return;
        }

        if (path.Equals("/swagger-login/send", StringComparison.OrdinalIgnoreCase) &&
            HttpMethods.IsPost(context.Request.Method))
        {
            var email = (await context.Request.ReadFormAsync())["email"].ToString().Trim().ToLowerInvariant();
            if (!AllowedEmails.Any(a => string.Equals(a.Trim(), email, StringComparison.OrdinalIgnoreCase)))
            {
                context.Response.StatusCode = 403;
                context.Response.ContentType = "text/html; charset=utf-8";
                await context.Response.WriteAsync(LoginHtml(error: "Unauthorized email address.", email: email));
                return;
            }

            var res = await otpService.SendOtpAsync(email, context.RequestAborted);
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.WriteAsync(res.Success
                ? LoginHtml(step: "verify", email: email, info: "OTP sent to " + email + ". Valid for 5 minutes.")
                : LoginHtml(error: res.Message, email: email));
            return;
        }

        if (path.Equals("/swagger-login/verify", StringComparison.OrdinalIgnoreCase) &&
            HttpMethods.IsPost(context.Request.Method))
        {
            var form = await context.Request.ReadFormAsync();
            var email = form["email"].ToString().Trim().ToLowerInvariant();
            var code = form["code"].ToString().Trim();

            var verify = otpService.VerifyOtp(email, code);
            if (!verify.Success || !AllowedEmails.Any(a => string.Equals(a.Trim(), email, StringComparison.OrdinalIgnoreCase)))
            {
                context.Response.StatusCode = 401;
                context.Response.ContentType = "text/html; charset=utf-8";
                await context.Response.WriteAsync(LoginHtml(step: "verify", email: email, error: verify.Message));
                return;
            }

            var token = CreateSignedToken(email);
            context.Response.Cookies.Append(CookieName, token, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Expires = DateTimeOffset.UtcNow.Add(SessionLifetime),
                Path = "/",
            });

            _ = bq.InsertRowAsync("rating_raw", "security_sessions", new Dictionary<string, object?>
            {
                ["session_id"] = Guid.NewGuid().ToString("N"),
                ["user_id"] = email,
                ["email"] = email,
                ["auth_type"] = "SWAGGER_OTP",
                ["action"] = "SWAGGER_LOGIN_SUCCESS",
                ["ip_address"] = context.Request.Headers["X-Forwarded-For"].FirstOrDefault()?.Split(',').FirstOrDefault()?.Trim()
                    ?? context.Connection.RemoteIpAddress?.ToString(),
                ["device_info"] = context.Request.Headers.UserAgent.ToString(),
            }, email, "SWAGGER_OTP_VERIFIED");

            context.Response.Redirect("/swagger/index.html");
            return;
        }

        if (path.Equals("/swagger-logout", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.Cookies.Delete(CookieName, new CookieOptions { Path = "/" });
            context.Response.Redirect("/swagger-login");
            return;
        }

        // Check signed session cookie for /swagger and /swagger/v1/swagger.json
        if (context.Request.Cookies.TryGetValue(CookieName, out var cookieVal) && ValidateSignedToken(cookieVal))
        {
            await next(context);
            return;
        }

        if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = 401;
            await context.Response.WriteAsJsonAsync(new { error = "Swagger OTP login required at /swagger-login" });
            return;
        }

        context.Response.Redirect("/swagger-login");
    }

    private static string CreateSignedToken(string email)
    {
        var exp = DateTimeOffset.UtcNow.Add(SessionLifetime).ToUnixTimeSeconds();
        var payload = $"{email}|{exp}";
        var sig = ComputeHmac(payload);
        return Convert.ToBase64String(Encoding.UTF8.GetBytes($"{payload}|{sig}"));
    }

    private static bool ValidateSignedToken(string token)
    {
        try
        {
            var raw = Encoding.UTF8.GetString(Convert.FromBase64String(token));
            var parts = raw.Split('|');
            if (parts.Length != 3) return false;
            var payload = $"{parts[0]}|{parts[1]}";
            if (!long.TryParse(parts[2 - 1], out var exp)) return false;
            if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > exp) return false;
            var expected = ComputeHmac(payload);
            return CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(expected),
                Encoding.UTF8.GetBytes(parts[2]));
        }
        catch
        {
            return false;
        }
    }

    private static string ComputeHmac(string payload)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(SigningSecret));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }

    private static string LoginHtml(string step = "send", string email = "", string? error = null, string? info = null)
    {
        var safeEmail = System.Net.WebUtility.HtmlEncode(email);
        var alert = error != null
            ? $"<div class='err'>{System.Net.WebUtility.HtmlEncode(error)}</div>"
            : info != null
                ? $"<div class='ok'>{System.Net.WebUtility.HtmlEncode(info)}</div>"
                : "";

        var form = step == "verify"
            ? $"""
              <form method="post" action="/swagger-login/verify">
                <input type="hidden" name="email" value="{safeEmail}" />
                <label>6-Digit OTP Code</label>
                <input type="text" name="code" placeholder="123456" maxlength="6" required autofocus />
                <button type="submit">Verify &amp; Open Swagger</button>
              </form>
              <a href="/swagger-login" class="link">Use a different email</a>
              """
            : $"""
              <form method="post" action="/swagger-login/send">
                <label>Authorized Admin Email</label>
                <input type="email" name="email" value="{safeEmail}" placeholder="admin@connectnexa.in" required autofocus />
                <button type="submit">Send OTP Code</button>
              </form>
              """;

        return $$"""
        <!doctype html>
        <html lang="en">
        <head>
          <meta charset="utf-8" />
          <meta name="viewport" content="width=device-width,initial-scale=1" />
          <title>Rate Anything API — OTP Login</title>
          <style>
            body { margin:0; font-family:system-ui,-apple-system,sans-serif; background:#F9FAFB; display:flex; align-items:center; justify-content:center; min-height:100vh; color:#2D3136; }
            .card { background:#fff; width:100%; max-width:380px; padding:32px; border-radius:18px; box-shadow:0 12px 32px rgba(0,0,0,.08); border:1px solid #E5E7EB; }
            h1 { margin:0 0 6px; font-size:22px; }
            p { margin:0 0 20px; font-size:13px; color:#6B7280; }
            label { display:block; font-size:12px; font-weight:700; margin-bottom:6px; color:#374151; }
            input { width:100%; box-sizing:border-box; padding:12px 14px; border:1px solid #CBD0D6; border-radius:12px; font-size:15px; margin-bottom:16px; outline:none; }
            input:focus { border-color:#F57C20; }
            button { width:100%; padding:13px; border:0; border-radius:12px; background:linear-gradient(90deg,#F57C20,#EAB308); color:#fff; font-weight:800; font-size:15px; cursor:pointer; }
            .err { background:#FEE2E2; color:#991B1B; padding:10px 12px; border-radius:10px; font-size:13px; margin-bottom:14px; }
            .ok { background:#DCFCE7; color:#166534; padding:10px 12px; border-radius:10px; font-size:13px; margin-bottom:14px; }
            .link { display:block; text-align:center; margin-top:14px; font-size:13px; color:#F57C20; text-decoration:none; font-weight:600; }
          </style>
        </head>
        <body>
          <div class="card">
            <h1>Swagger OTP Gate</h1>
            <p>Protected documentation for <strong>Rate Anything API</strong>. Only authorized emails receive a login OTP.</p>
            {{alert}}
            {{form}}
          </div>
        </body>
        </html>
        """;
    }
}
