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
    var title = System.Net.WebUtility.HtmlEncode(entity?.Name ?? "Rate Anything");
    var desc = System.Net.WebUtility.HtmlEncode(
        entity != null
            ? $"{entity.OverallRating:0.0}/5 stars ({entity.TotalReviews} reviews) — {entity.Description}"
            : "View verified reviews, photos & community alerts on Rate Anything.");
    var img = System.Net.WebUtility.HtmlEncode(entity?.ImageUrl ?? "");
    var ogImageTag = string.IsNullOrWhiteSpace(img) ? "" : $"<meta property=\"og:image\" content=\"{img}\" />";
    var imgHtml = string.IsNullOrWhiteSpace(img) ? "" : $"<img src=\"{img}\" alt=\"{title}\" style=\"width:100%;max-height:280px;object-fit:cover;border-radius:14px;margin-bottom:16px;\" />";
    var appLink = $"ratingapp://item/{System.Net.WebUtility.UrlEncode(id)}";
    var playLink = "https://play.google.com/store/apps/details?id=com.ratingplatform.rating";

    var html = $$"""
    <!doctype html>
    <html lang="en">
    <head>
      <meta charset="utf-8" />
      <meta name="viewport" content="width=device-width,initial-scale=1" />
      <title>{{title}} — Rate Anything</title>
      <meta property="og:title" content="{{title}}" />
      <meta property="og:description" content="{{desc}}" />
      <meta property="og:type" content="website" />
      {{ogImageTag}}
      <meta name="twitter:card" content="summary_large_image" />
      <meta name="twitter:title" content="{{title}}" />
      <meta name="twitter:description" content="{{desc}}" />
      <style>
        body { margin:0; font-family:system-ui,-apple-system,sans-serif; background:#F9FAFB; display:flex; align-items:center; justify-content:center; min-height:100vh; padding:16px; color:#2D3136; }
        .card { background:#fff; max-width:420px; width:100%; border-radius:20px; padding:20px; box-shadow:0 12px 32px rgba(0,0,0,.08); border:1px solid #E5E7EB; text-align:center; }
        h1 { margin:0 0 8px; font-size:22px; }
        p { margin:0 0 20px; font-size:14px; color:#6B7280; line-height:1.45; }
        a.btn { display:block; padding:14px; border-radius:14px; text-decoration:none; font-weight:800; font-size:15px; margin-bottom:10px; }
        .primary { background:linear-gradient(90deg,#F57C20,#EAB308); color:#fff; }
        .secondary { background:#F3F4F6; color:#2D3136; }
      </style>
    </head>
    <body>
      <div class="card">
        {{imgHtml}}
        <h1>{{title}}</h1>
        <p>{{desc}}</p>
        <a class="btn primary" href="{{appLink}}">Open in Rate Anything App</a>
        <a class="btn secondary" href="{{playLink}}">Get it on Google Play</a>
      </div>
      <script>
        setTimeout(function () { window.location.href = "{{appLink}}"; }, 250);
      </script>
    </body>
    </html>
    """;
    return Results.Content(html, "text/html; charset=utf-8");
});

app.MapControllers();

app.Run();
