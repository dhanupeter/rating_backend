using Microsoft.AspNetCore.Mvc;
using Rating.API.DTOs;
using Rating.API.Models;
using Rating.API.Services;

namespace Rating.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class ReviewsController : ControllerBase
{
    private readonly ISpannerService _spannerService;
    private readonly IEngagementService _engagementService;
    private readonly IBigQueryWriter _bq;
    private readonly ILogger<ReviewsController> _logger;

    public ReviewsController(ISpannerService spannerService, IEngagementService engagementService, IBigQueryWriter bq, ILogger<ReviewsController> logger)
    {
        _spannerService = spannerService;
        _engagementService = engagementService;
        _bq = bq;
        _logger = logger;
    }

    [HttpGet("entity/{entityId}")]
    public async Task<ActionResult<List<Review>>> GetByEntity(string entityId)
    {
        var reviews = await _spannerService.GetReviewsByEntityIdAsync(entityId);
        return Ok(reviews);
    }

    [HttpPost("entity/{entityId}")]
    public async Task<ActionResult<Review>> CreateReview(string entityId, [FromBody] CreateReviewRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.UserId))
        {
            return BadRequest(new { message = "UserId is required" });
        }

        var review = await _spannerService.AddReviewAsync(entityId, request);

        _ = _bq.InsertRowAsync("rating_raw", "reviews", new Dictionary<string, object?>
        {
            ["review_id"] = review.ReviewId,
            ["entity_id"] = entityId,
            ["user_id"] = request.UserId,
            ["overall_rating"] = request.OverallRating,
            ["title"] = request.Title,
            ["review_text"] = request.ReviewText,
            ["verification_level"] = request.VerificationLevel,
            ["helpful_votes"] = 0L,
            ["is_flagged"] = false,
        }, request.UserId, "REVIEW_SUBMITTED");

        _ = _bq.InsertRowAsync("rating_analytics", "rating_events", new Dictionary<string, object?>
        {
            ["event_id"] = Guid.NewGuid().ToString("N"),
            ["event_type"] = "RATING_SUBMITTED",
            ["entity_id"] = entityId,
            ["entity_name"] = request.Title ?? entityId,
            ["entity_type"] = "ENTITY",
            ["rating"] = request.OverallRating,
            ["user_id"] = request.UserId,
            ["occurred_at"] = DateTime.UtcNow,
        }, request.UserId, "REVIEW_SUBMITTED");

        var ratedEntity = await _spannerService.GetEntityByIdAsync(entityId);
        var entityTitle = !string.IsNullOrWhiteSpace(ratedEntity?.Name) ? ratedEntity!.Name : "Rating Published";
        await _engagementService.CreateNotificationAsync(new NotificationRecord
        {
            UserId = request.UserId,
            Title = entityTitle,
            Body = !string.IsNullOrWhiteSpace(ratedEntity?.Name)
                ? $"Your {request.OverallRating:0.0}-star rating for {ratedEntity!.Name} is now live."
                : $"Your {request.OverallRating:0.0}-star rating is now live.",
            DetailMessage = request.ReviewText ?? "Thanks for contributing a verified rating!",
            Type = "RATING",
            ActorUserId = request.UserId,
            TargetType = ratedEntity?.EntityType ?? "ENTITY",
            TargetId = entityId,
            PointsDelta = 10,
        });

        return Ok(review);
    }

    [HttpPost("entity/{entityId}/{reviewId}/helpful")]
    public async Task<ActionResult> VoteHelpful(string entityId, string reviewId, [FromQuery] string userId)
    {
        var success = await _spannerService.VoteHelpfulAsync(entityId, reviewId, userId);
        if (!success) return NotFound(new { message = "Review not found" });
        return Ok(new { success = true });
    }
}
