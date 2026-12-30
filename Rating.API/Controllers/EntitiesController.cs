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
    private readonly ILogger<EntitiesController> _logger;

    public EntitiesController(ISpannerService spannerService, GooglePlacesService placesService, IBigQueryWriter bq, ILogger<EntitiesController> logger)
    {
        _spannerService = spannerService;
        _placesService = placesService;
        _bq = bq;
        _logger = logger;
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
