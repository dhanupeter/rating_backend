using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Rating.API.DTOs;
using Rating.API.Models;
using Rating.API.Services;

namespace Rating.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class EntitiesController : ControllerBase
{
    private readonly ISpannerService _spannerService;
    private readonly GooglePlacesService _placesService;
    private readonly IBigQueryWriter _bq;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<EntitiesController> _logger;

    private static readonly Regex OgTitleRegex = new(
        "<meta[^>]+property=[\"']og:title[\"'][^>]+content=[\"']([^\"']+)[\"']",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TitleTagRegex = new(
        "<title[^>]*>(.*?)</title>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    public EntitiesController(
        ISpannerService spannerService,
        GooglePlacesService placesService,
        IBigQueryWriter bq,
        IHttpClientFactory httpClientFactory,
        ILogger<EntitiesController> logger)
    {
        _spannerService = spannerService;
        _placesService = placesService;
        _bq = bq;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    [HttpGet("check-link")]
    public async Task<IActionResult> CheckLink([FromQuery] string? url)
    {
        var raw = (url ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Ok(new
            {
                isValid = false,
                isReachable = false,
                statusCode = 0,
                normalizedUrl = string.Empty,
                domain = string.Empty,
                platform = "Unknown",
                pageTitle = (string?)null,
                message = "Please enter a product or place link to check.",
            });
        }

        var normalized = raw;
        if (!normalized.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !normalized.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "https://" + normalized;
        }

        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            !uri.Host.Contains('.'))
        {
            return Ok(new
            {
                isValid = false,
                isReachable = false,
                statusCode = 0,
                normalizedUrl = normalized,
                domain = string.Empty,
                platform = "Unknown",
                pageTitle = (string?)null,
                message = "Invalid link format. Enter a valid http:// or https:// URL.",
            });
        }

        // SSRF protection: reject loopback, link-local, or private network hosts
        if (IsPrivateOrLocalHost(uri.Host))
        {
            return Ok(new
            {
                isValid = false,
                isReachable = false,
                statusCode = 0,
                normalizedUrl = normalized,
                domain = uri.Host.ToLowerInvariant(),
                platform = "Blocked",
                pageTitle = (string?)null,
                message = "Local or private network URLs are not allowed.",
            });
        }

        var domain = uri.Host.ToLowerInvariant();
        if (domain.StartsWith("www.")) domain = domain[4..];
        var (platform, isKnownStore) = DetectPlatform(domain, uri.AbsoluteUri);

        try
        {
            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(4.5);
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 Chrome/126.0 Mobile Safari/537.36");
            req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml;q=0.9,*/*;q=0.8");

            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            var code = (int)resp.StatusCode;
            var reachable = code >= 200 && code < 400;
            string? pageTitle = null;

            if (reachable && resp.Content.Headers.ContentType?.MediaType?.Contains("html", StringComparison.OrdinalIgnoreCase) == true)
            {
                await using var stream = await resp.Content.ReadAsStreamAsync();
                var buf = new byte[32768];
                var read = await stream.ReadAsync(buf.AsMemory(0, buf.Length));
                if (read > 0)
                {
                    var html = System.Text.Encoding.UTF8.GetString(buf, 0, read);
                    var og = OgTitleRegex.Match(html);
                    var rawTitle = og.Success ? og.Groups[1].Value : TitleTagRegex.Match(html).Groups[1].Value;
                    rawTitle = WebUtility.HtmlDecode(rawTitle ?? string.Empty).Trim();
                    rawTitle = Regex.Replace(rawTitle, "\\s+", " ");
                    if (!string.IsNullOrWhiteSpace(rawTitle) && rawTitle.Length <= 160 &&
                        !rawTitle.Contains("Robot Check", StringComparison.OrdinalIgnoreCase) &&
                        !rawTitle.Contains("Access Denied", StringComparison.OrdinalIgnoreCase) &&
                        !rawTitle.Contains("Just a moment", StringComparison.OrdinalIgnoreCase))
                    {
                        pageTitle = rawTitle;
                    }
                }
            }

            // Major stores often return 403/405/429/503 to cloud server IPs even for valid live product URLs
            if (!reachable && isKnownStore && (code == 403 || code == 405 || code == 429 || code == 503))
            {
                return Ok(new
                {
                    isValid = true,
                    isReachable = true,
                    statusCode = code,
                    normalizedUrl = uri.AbsoluteUri,
                    domain,
                    platform,
                    pageTitle,
                    message = $"Valid {platform} link checked.",
                });
            }

            return Ok(new
            {
                isValid = true,
                isReachable = reachable,
                statusCode = code,
                normalizedUrl = uri.AbsoluteUri,
                domain,
                platform,
                pageTitle,
                message = reachable
                    ? $"Live {platform} link checked."
                    : $"Link returned HTTP {code}. Please double-check the URL.",
            });
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Product link check failed for {Url}", uri.AbsoluteUri);
            return Ok(new
            {
                isValid = true,
                isReachable = isKnownStore,
                statusCode = 0,
                normalizedUrl = uri.AbsoluteUri,
                domain,
                platform,
                pageTitle = (string?)null,
                message = isKnownStore
                    ? $"Valid {platform} link format (live preview timed out)."
                    : "Could not reach this link. Please double-check the URL.",
            });
        }
    }

    private static bool IsPrivateOrLocalHost(string host)
    {
        var lower = host.Trim().ToLowerInvariant();
        if (lower == "localhost" || lower.EndsWith(".local") || lower.EndsWith(".internal")) return true;
        if (IPAddress.TryParse(lower, out var ip))
        {
            if (IPAddress.IsLoopback(ip)) return true;
            var bytes = ip.GetAddressBytes();
            if (bytes.Length == 4)
            {
                if (bytes[0] == 10) return true;
                if (bytes[0] == 127) return true;
                if (bytes[0] == 169 && bytes[1] == 254) return true;
                if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true;
                if (bytes[0] == 192 && bytes[1] == 168) return true;
            }
        }
        return false;
    }

    private static (string Platform, bool IsKnownStore) DetectPlatform(string domain, string fullUrl)
    {
        if (domain.Contains("amazon.") || domain == "amzn.in" || domain == "amzn.to" || domain == "a.co")
            return ("Amazon", true);
        if (domain.Contains("flipkart.") || domain == "dl.flipkart.com" || domain == "fkrt.it")
            return ("Flipkart", true);
        if (domain.Contains("myntra.")) return ("Myntra", true);
        if (domain.Contains("meesho.")) return ("Meesho", true);
        if (domain.Contains("ajio.")) return ("Ajio", true);
        if (domain.Contains("nykaa.")) return ("Nykaa", true);
        if (domain.Contains("swiggy.")) return ("Swiggy", true);
        if (domain.Contains("zomato.")) return ("Zomato", true);
        if (domain.Contains("blinkit.") || domain.Contains("zeptonow.") || domain.Contains("bigbasket."))
            return ("Quick Commerce", true);
        if (domain == "maps.app.goo.gl" || domain == "goo.gl" ||
            (domain.Contains("google.") && fullUrl.Contains("/maps", StringComparison.OrdinalIgnoreCase)))
            return ("Google Maps", true);
        if (domain.Contains("youtube.") || domain == "youtu.be") return ("YouTube", true);
        if (domain.Contains("instagram.")) return ("Instagram", true);
        return ("Website", false);
    }

    [HttpGet("nearby")]
    public async Task<ActionResult<List<Entity>>> GetNearby(
        [FromQuery] double lat,
        [FromQuery] double lng,
        [FromQuery] int radius = 5000,
        [FromQuery] string? category = null)
    {
        var places = await _placesService.SearchNearbyAsync(lat, lng, radius, category);
        return Ok(places);
    }

    [HttpGet]
    public async Task<ActionResult<List<Entity>>> GetAll(
        [FromQuery] string? type,
        [FromQuery] string? category,
        [FromQuery] string? search,
        [FromQuery] string? viewerUserId,
        [FromQuery] int? page = null,
        [FromQuery] int? limit = null)
    {
        var entities = await _spannerService.GetAllEntitiesAsync(type, category, viewerUserId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = search.Trim();
            entities = entities
                .Where(e =>
                    (e.Name?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (e.Description?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (e.Category?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    e.Locations.Any(l =>
                        (l.City?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (l.Name?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)))
                .ToList();
        }
        if (limit.HasValue && limit.Value > 0)
        {
            var p = Math.Max(1, page ?? 1);
            var take = Math.Clamp(limit.Value, 1, 100);
            entities = entities.Skip((p - 1) * take).Take(take).ToList();
        }
        return Ok(entities);
    }

    public record HideEntityRequest(string UserId, bool IsHidden = true);

    [HttpPut("{id}/hide")]
    public async Task<IActionResult> Hide(string id, [FromBody] HideEntityRequest request)
    {
        var (ok, entity, error) = await _spannerService.SetEntityVisibilityAsync(id, request.UserId, request.IsHidden, null);
        if (!ok) return error == "Entity not found" ? NotFound(new { message = error }) : StatusCode(403, new { message = error });
        return Ok(new { success = true, status = entity!.Status, isHidden = entity.IsHidden, entity });
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> SoftDelete(string id, [FromQuery] string userId)
    {
        var (ok, entity, error) = await _spannerService.SetEntityVisibilityAsync(id, userId, null, true);
        if (!ok) return error == "Entity not found" ? NotFound(new { message = error }) : StatusCode(403, new { message = error });
        return Ok(new { success = true, status = "DELETED", isDeleted = true, entity });
    }

    [HttpGet("{id}")]
    public async Task<ActionResult<Entity>> GetById(string id)
    {
        var entity = await _spannerService.GetEntityByIdAsync(id);
        if (entity == null) return NotFound(new { message = $"Entity {id} not found" });
        return Ok(entity);
    }

    [HttpGet("search")]
    public async Task<ActionResult<List<Entity>>> Search([FromQuery] string q)
    {
        var results = await _spannerService.SearchEntitiesAsync(q);
        return Ok(results);
    }

    [HttpPost]
    public async Task<ActionResult<Entity>> Create([FromBody] CreateEntityRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return BadRequest(new { message = "Entity Name is required" });
        }

        var entity = await _spannerService.CreateEntityAsync(request);

        _ = _bq.InsertRowAsync("rating_raw", "entities", new Dictionary<string, object?>
        {
            ["entity_id"] = entity.EntityId,
            ["entity_type"] = entity.EntityType ?? "PLACE",
            ["category"] = entity.Category ?? "GENERAL",
            ["name"] = entity.Name,
            ["description"] = entity.Description,
            ["location_label"] = entity.Locations.FirstOrDefault()?.Name ?? entity.Locations.FirstOrDefault()?.City,
            ["city"] = entity.Locations.FirstOrDefault()?.City,
            ["state"] = entity.Locations.FirstOrDefault()?.State,
            ["postal_code"] = entity.Locations.FirstOrDefault()?.PostalCode,
            ["latitude"] = entity.Locations.FirstOrDefault()?.Latitude,
            ["longitude"] = entity.Locations.FirstOrDefault()?.Longitude,
            ["image_url"] = entity.ImageUrl,
            ["overall_rating"] = entity.OverallRating,
            ["total_reviews"] = entity.TotalReviews,
            ["verified_reviews"] = entity.VerifiedReviews,
        }, !string.IsNullOrWhiteSpace(entity.CreatedBy) ? entity.CreatedBy : "api-user", "ENTITY_CREATED");

        return CreatedAtAction(nameof(GetById), new { id = entity.EntityId }, entity);
    }
}
