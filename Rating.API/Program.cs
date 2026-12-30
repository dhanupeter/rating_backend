using Rating.API.Models;
using Rating.API.Services;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddHttpClient();
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
});

// Core Services
builder.Services.AddSingleton<ISpannerService, SpannerService>();
builder.Services.AddSingleton<INotificationService, FirebaseNotificationService>();
builder.Services.AddSingleton<ILocationService, GeoapifyLocationService>();
builder.Services.AddSingleton<IAuditLogService, AuditLogService>();
builder.Services.AddSingleton<GooglePlacesService>();
builder.Services.AddSingleton<IEmailOtpService, EmailOtpService>();
builder.Services.AddSingleton<IBigQueryAnalyticsService, BigQueryAnalyticsService>();
builder.Services.AddSingleton<IBigQueryWriter, BigQueryWriter>();
builder.Services.AddSingleton<IEngagementService, EngagementService>();
builder.Services.AddSingleton<SocialPlatformService>();
builder.Services.AddSingleton<CommunityFeatureService>();

// CORS configuration for Flutter mobile & web clients
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAll", policy =>
    {
        policy.AllowAnyOrigin()
              .AllowAnyMethod()
              .AllowAnyHeader();
    });
});

var app = builder.Build();

app.UseResponseCompression();

// Protect Swagger behind Email OTP login gate (admin@connectnexa.in)
app.UseMiddleware<Rating.API.Middleware.SwaggerOtpGateMiddleware>();

// Configure Swagger for all environments
app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "Rate Anything API v1");
});

app.UseCors("AllowAll");
app.UseMiddleware<Rating.API.Middleware.AuthGuardMiddleware>();
app.UseAuthorization();

// Root & Health Endpoints
app.MapGet("/", () => Results.Ok(new
{
    service = "Rate Anything API",
    status = "Running",
    version = "1.0.0",
    environment = app.Environment.EnvironmentName,
    endpoints = new[]
    {
        "/swagger",
        "/health",
        "/health/database",
        "/api/entities",
        "/api/issues",
        "/api/criteria?entityType=PLACE",
        "/api/location/search?query=Coimbatore"
    },
    timestamp = DateTime.UtcNow
}));

app.MapGet("/health", () => Results.Ok(new
{
    status = "Healthy",
    service = "Rate Anything API",
    timestamp = DateTime.UtcNow
}));

app.MapGet("/health/database", async (ISpannerService spanner) =>
{
    try
    {
        var entities = await spanner.GetAllEntitiesAsync();
        return Results.Ok(new
        {
            status = "Connected",
            database = "rating",
            instance = "event-spanner",
            project = "event-506117",
            entitiesCount = entities.Count,
            timestamp = DateTime.UtcNow
        });
    }
    catch (Exception ex)
    {
        return Results.Problem(
            detail: ex.Message,
            title: "Spanner Health Check Failed",
            statusCode: 500
        );
    }
});

// Rich Open Graph Share Preview Page (WhatsApp / Telegram / X card + Open in App deep link)
app.MapGet("/item/{id}", async (string id, ISpannerService spanner) =>
{
    var entity = await spanner.GetEntityByIdAsync(id);
    var title = System.Net.WebUtility.HtmlEncode(entity?.Name ?? "Rating");
    var desc = System.Net.WebUtility.HtmlEncode(
        entity != null
            ? $"{entity.OverallRating:0.0}/5 stars ({entity.TotalReviews} reviews) — {entity.Description}"
            : "View verified reviews, photos & community alerts on Rating.");
    var img = System.Net.WebUtility.HtmlEncode(entity?.ImageUrl ?? "");
    var ogImageTag = string.IsNullOrWhiteSpace(img) ? "" : $"<meta property=\"og:image\" content=\"{img}\" />";
    var imgHtml = string.IsNullOrWhiteSpace(img) ? "" : $"<img src=\"{img}\" alt=\"{title}\" style=\"width:100%;max-height:280px;object-fit:cover;border-radius:14px;margin-bottom:16px;\" />";
    var encodedId = System.Net.WebUtility.UrlEncode(id);
    var appLink = $"ratingapp://item/{encodedId}";
    var playLink = "https://play.google.com/store/apps/details?id=com.ratingplatform.rating";
    var intentLink = $"intent://item/{encodedId}#Intent;scheme=ratingapp;package=com.ratingplatform.rating;S.browser_fallback_url={System.Net.WebUtility.UrlEncode(playLink)};end";

    var html = $$"""
    <!doctype html>
    <html lang="en">
    <head>
      <meta charset="utf-8" />
      <meta name="viewport" content="width=device-width,initial-scale=1" />
      <title>{{title}} — Rating</title>
      <meta property="og:title" content="{{title}}" />
      <meta property="og:description" content="{{desc}}" />
      <meta property="og:type" content="website" />
      {{ogImageTag}}
      <meta name="twitter:card" content="summary_large_image" />
      <meta name="twitter:title" content="{{title}}" />
      <meta name="twitter:description" content="{{desc}}" />
      <style>
        body { margin:0; font-family:system-ui,-apple-system,sans-serif; background:#FFFBF8; display:flex; align-items:center; justify-content:center; min-height:100vh; padding:16px; color:#23140E; }
        .card { background:#fff; max-width:420px; width:100%; border-radius:20px; padding:20px; box-shadow:0 12px 32px rgba(255,90,44,.12); border:1px solid #F2DFD5; text-align:center; }
        h1 { margin:0 0 8px; font-size:22px; }
        p { margin:0 0 20px; font-size:14px; color:#7A5A4D; line-height:1.45; }
        a.btn { display:block; padding:14px; border-radius:14px; text-decoration:none; font-weight:800; font-size:15px; margin-bottom:10px; }
        .primary { background:linear-gradient(90deg,#FF5A2C,#FFB020); color:#fff; }
        .secondary { background:#FFF2EC; color:#23140E; }
      </style>
    </head>
    <body>
      <div class="card">
        {{imgHtml}}
        <h1>{{title}}</h1>
        <p>{{desc}}</p>
        <a class="btn primary" href="{{intentLink}}">Open in Rating App</a>
        <a class="btn secondary" href="{{playLink}}">Get it on Google Play</a>
      </div>
      <script>
        (function () {
          var isAndroid = /Android/i.test(navigator.userAgent || "");
          window.location.href = isAndroid ? "{{intentLink}}" : "{{appLink}}";
        })();
      </script>
    </body>
    </html>
    """;
    return Results.Content(html, "text/html; charset=utf-8");
});

// Profile QR & Share Deep-Link Page (/u/{userId} and /profile/{userId}) -> opens Rating app directly
async Task<IResult> RenderProfileDeepLinkPage(string userId, ISpannerService spanner)
{
    UserProfile? profile = null;
    try { profile = await spanner.GetUserProfileAsync(userId); } catch { }
    var name = System.Net.WebUtility.HtmlEncode(
        !string.IsNullOrWhiteSpace(profile?.FullName) ? profile!.FullName : "Rating Member");
    var handle = !string.IsNullOrWhiteSpace(profile?.Nickname)
        ? "@" + System.Net.WebUtility.HtmlEncode(profile!.Nickname!.TrimStart('@'))
        : "";
    var trustPts = profile?.ReputationScore ?? 0;
    var desc = System.Net.WebUtility.HtmlEncode(
        $"Trust Score: {trustPts} pts · View verified reviews, followers & badges on Rating.");
    var rawPhoto = profile?.PhotoUrl ?? "";
    var photo = rawPhoto.StartsWith("http", StringComparison.OrdinalIgnoreCase)
        ? System.Net.WebUtility.HtmlEncode(rawPhoto)
        : "";
    var ogImageTag = string.IsNullOrWhiteSpace(photo) ? "" : $"<meta property=\"og:image\" content=\"{photo}\" />";
    var avatarHtml = string.IsNullOrWhiteSpace(photo)
        ? $"<div style=\"width:84px;height:84px;border-radius:50%;margin:0 auto 14px;background:linear-gradient(135deg,#FF5A2C,#FFB020);color:#fff;font-size:34px;font-weight:900;display:flex;align-items:center;justify-content:center;\">{name[0]}</div>"
        : $"<img src=\"{photo}\" alt=\"{name}\" style=\"width:84px;height:84px;border-radius:50%;object-fit:cover;margin:0 auto 14px;border:3px solid #FF5A2C;\" />";
    var encodedId = System.Net.WebUtility.UrlEncode(userId);
    var appLink = $"ratingapp://user/{encodedId}";
    var playLink = "https://play.google.com/store/apps/details?id=com.ratingplatform.rating";
    var intentLink = $"intent://user/{encodedId}#Intent;scheme=ratingapp;package=com.ratingplatform.rating;S.browser_fallback_url={System.Net.WebUtility.UrlEncode(playLink)};end";

    var html = $$"""
    <!doctype html>
    <html lang="en">
    <head>
      <meta charset="utf-8" />
      <meta name="viewport" content="width=device-width,initial-scale=1" />
      <title>{{name}} — Rating Profile</title>
      <meta property="og:title" content="{{name}} on Rating" />
      <meta property="og:description" content="{{desc}}" />
      <meta property="og:type" content="profile" />
      {{ogImageTag}}
      <style>
        body { margin:0; font-family:system-ui,-apple-system,sans-serif; background:#FFFBF8; display:flex; align-items:center; justify-content:center; min-height:100vh; padding:16px; color:#23140E; }
        .card { background:#fff; max-width:400px; width:100%; border-radius:22px; padding:24px; box-shadow:0 12px 32px rgba(255,90,44,.14); border:1px solid #F2DFD5; text-align:center; }
        h1 { margin:0 0 4px; font-size:22px; }
        .handle { color:#FF5A2C; font-weight:800; font-size:13px; margin:0 0 8px; }
        p { margin:0 0 20px; font-size:14px; color:#7A5A4D; line-height:1.45; }
        a.btn { display:block; padding:14px; border-radius:14px; text-decoration:none; font-weight:800; font-size:15px; margin-bottom:10px; }
        .primary { background:linear-gradient(90deg,#FF5A2C,#FFB020); color:#fff; }
        .secondary { background:#FFF2EC; color:#23140E; }
      </style>
    </head>
    <body>
      <div class="card">
        {{avatarHtml}}
        <h1>{{name}}</h1>
        <div class="handle">{{handle}}</div>
        <p>{{desc}}</p>
        <a class="btn primary" href="{{intentLink}}">Open Profile in Rating App</a>
        <a class="btn secondary" href="{{playLink}}">Get Rating on Google Play</a>
      </div>
      <script>
        (function () {
          var isAndroid = /Android/i.test(navigator.userAgent || "");
          window.location.href = isAndroid ? "{{intentLink}}" : "{{appLink}}";
        })();
      </script>
    </body>
    </html>
    """;
    return Results.Content(html, "text/html; charset=utf-8");
}

app.MapGet("/u/{userId}", RenderProfileDeepLinkPage);
app.MapGet("/profile/{userId}", RenderProfileDeepLinkPage);

// App Version & Automatic Play Store Update Notification Endpoints
var appVersionLock = new object();
var appVersionPath = Path.Combine(AppContext.BaseDirectory, "data", "app_version.json");
const string defaultPlayStoreUrl = "https://play.google.com/store/apps/details?id=com.ratingplatform.rating";

AppVersionState ReadAppVersionState()
{
    lock (appVersionLock)
    {
        try
        {
            if (File.Exists(appVersionPath))
            {
                var json = File.ReadAllText(appVersionPath);
                var parsed = System.Text.Json.JsonSerializer.Deserialize<AppVersionState>(
                    json,
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (parsed != null) return parsed;
            }
        }
        catch { }
        return new AppVersionState
        {
            LatestBuildNumber = 1,
            LatestVersionName = "1.0.1",
            MinRequiredBuildNumber = 0,
            PlayStoreUrl = defaultPlayStoreUrl,
            ReleaseNotes = "New improvements, bug fixes, and features are ready on Google Play!",
            ForceUpdate = false,
            UpdatedAt = DateTime.UtcNow,
        };
    }
}

void WriteAppVersionState(AppVersionState state)
{
    lock (appVersionLock)
    {
        var dir = Path.GetDirectoryName(appVersionPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = appVersionPath + ".tmp";
        File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(state));
        File.Move(tmp, appVersionPath, overwrite: true);
    }
}

app.MapGet("/api/app-version", () => Results.Ok(ReadAppVersionState()));

app.MapPost("/api/app-version", async (AppVersionUpdateRequest req, INotificationService notifications) =>
{
    var current = ReadAppVersionState();
    var nextBuild = req.LatestBuildNumber > 0 ? req.LatestBuildNumber : current.LatestBuildNumber;
    var nextState = new AppVersionState
    {
        LatestBuildNumber = nextBuild,
        LatestVersionName = string.IsNullOrWhiteSpace(req.LatestVersionName) ? current.LatestVersionName : req.LatestVersionName.Trim(),
        MinRequiredBuildNumber = req.MinRequiredBuildNumber ?? current.MinRequiredBuildNumber,
        PlayStoreUrl = string.IsNullOrWhiteSpace(req.PlayStoreUrl) ? defaultPlayStoreUrl : req.PlayStoreUrl.Trim(),
        ReleaseNotes = string.IsNullOrWhiteSpace(req.ReleaseNotes)
            ? "A new version of Rating is available on Google Play. Tap to update!"
            : req.ReleaseNotes.Trim(),
        ForceUpdate = req.ForceUpdate ?? false,
        UpdatedAt = DateTime.UtcNow,
    };
    WriteAppVersionState(nextState);

    if (req.NotifyUsers ?? true)
    {
        try
        {
            await notifications.SendPushNotificationAsync(
                title: $"New Rating Update Ready (v{nextState.LatestVersionName})",
                body: $"{nextState.ReleaseNotes} — Tap to update on Google Play.",
                topic: "app_updates",
                data: new Dictionary<string, string>
                {
                    ["type"] = "APP_UPDATE",
                    ["playStoreUrl"] = nextState.PlayStoreUrl,
                    ["buildNumber"] = nextState.LatestBuildNumber.ToString(),
                    ["versionName"] = nextState.LatestVersionName,
                });
        }
        catch { }
    }

    return Results.Ok(nextState);
});

app.MapControllers();

app.Run();

public class AppVersionState
{
    public int LatestBuildNumber { get; set; } = 1;
    public string LatestVersionName { get; set; } = "1.0.1";
    public int MinRequiredBuildNumber { get; set; } = 0;
    public string PlayStoreUrl { get; set; } = "https://play.google.com/store/apps/details?id=com.ratingplatform.rating";
    public string ReleaseNotes { get; set; } = string.Empty;
    public bool ForceUpdate { get; set; } = false;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class AppVersionUpdateRequest
{
    public int LatestBuildNumber { get; set; }
    public string? LatestVersionName { get; set; }
    public int? MinRequiredBuildNumber { get; set; }
    public string? PlayStoreUrl { get; set; }
    public string? ReleaseNotes { get; set; }
    public bool? ForceUpdate { get; set; }
    public bool? NotifyUsers { get; set; }
}
