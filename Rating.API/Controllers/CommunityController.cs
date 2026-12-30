using Microsoft.AspNetCore.Mvc;
using Rating.API.Services;

namespace Rating.API.Controllers;

[ApiController]
[Route("api/community")]
public class CommunityController(CommunityFeatureService community) : ControllerBase
{
    // ---- Ask Nearby ----
    [HttpGet("ask-nearby")]
    public IActionResult GetQuestions(
        [FromQuery] string? category = null,
        [FromQuery] string? search = null,
        [FromQuery] int? page = null,
        [FromQuery] int? limit = null)
        => Ok(community.GetQuestions(category, search, page, limit));

    [HttpPost("ask-nearby")]
    public IActionResult CreateQuestion([FromBody] CreateQuestionDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.UserId) || string.IsNullOrWhiteSpace(dto.Title))
            return BadRequest(new { message = "userId and title are required" });

        var created = community.CreateQuestion(
            dto.UserId, dto.UserName ?? "Rating Member", dto.Title, dto.Details ?? string.Empty,
            dto.Category ?? "GENERAL", dto.Location ?? "Local Area", dto.RadiusKm ?? 10.0);
        return Ok(created);
    }

    [HttpPost("ask-nearby/{questionId}/answers")]
    public async Task<IActionResult> AddAnswer(string questionId, [FromBody] CreateAnswerDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.UserId) || string.IsNullOrWhiteSpace(dto.AnswerText))
            return BadRequest(new { message = "userId and answerText are required" });

        var ans = await community.AddAnswerAsync(
            questionId, dto.UserId, dto.UserName ?? "Rating Member", dto.AnswerText,
            dto.TaggedEntityId, dto.TaggedEntityName, dto.TaggedEntityCategory, dto.TaggedEntityRating);
        if (ans == null) return NotFound(new { message = "Question not found" });
        return Ok(ans);
    }

    [HttpPost("ask-nearby/{questionId}/answers/{answerId}/helpful")]
    public async Task<IActionResult> MarkHelpful(string questionId, string answerId, [FromQuery] string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return BadRequest(new { message = "userId is required" });
        var (ok, count) = await community.MarkAnswerHelpfulAsync(questionId, answerId, userId);
        if (!ok) return NotFound(new { message = "Answer not found" });
        return Ok(new { success = true, helpfulCount = count });
    }

    // ---- Trust Radar Alerts ----
    [HttpGet("alerts")]
    public IActionResult GetAlerts(
        [FromQuery] string? entityId = null,
        [FromQuery] string? alertType = null,
        [FromQuery] int? page = null,
        [FromQuery] int? limit = null)
        => Ok(community.GetAlerts(entityId, alertType, page, limit));

    [HttpPost("alerts")]
    public IActionResult CreateAlert([FromBody] CreateAlertDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.UserId) || string.IsNullOrWhiteSpace(dto.Title))
            return BadRequest(new { message = "userId and title are required" });
        var created = community.CreateAlert(
            dto.UserId, dto.UserName ?? "Rating Member", dto.Title, dto.Details ?? string.Empty,
            dto.AlertType ?? "OVERCHARGE", dto.Severity ?? "MEDIUM", dto.Location ?? "Local Area",
            dto.EntityId, dto.EntityName, dto.ProofPhotoUrl);
        return Ok(created);
    }

    [HttpPost("alerts/{alertId}/confirm")]
    public IActionResult ConfirmAlert(string alertId, [FromQuery] string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return BadRequest(new { message = "userId is required" });
        var (ok, count, verified) = community.ConfirmAlert(alertId, userId);
        if (!ok) return NotFound(new { message = "Alert not found" });
        return Ok(new { success = true, confirmationsCount = count, isVerifiedAlert = verified });
    }

    // ---- Owner / Official Responses ----
    [HttpGet("owner-responses")]
    public IActionResult GetOwnerResponses([FromQuery] string entityId)
    {
        if (string.IsNullOrWhiteSpace(entityId))
            return BadRequest(new { message = "entityId is required" });
        return Ok(community.GetOwnerResponses(entityId));
    }

    [HttpPost("owner-responses")]
    public IActionResult AddOwnerResponse([FromBody] CreateOwnerResponseDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.EntityId) || string.IsNullOrWhiteSpace(dto.ResponderUserId) ||
            string.IsNullOrWhiteSpace(dto.ResponseText))
            return BadRequest(new { message = "entityId, responderUserId, and responseText are required" });
        var created = community.AddOwnerResponse(
            dto.EntityId, dto.ResponderUserId, dto.ResponderName ?? "Verified Owner",
            dto.RoleLabel ?? "Verified Owner", dto.ResponseText, dto.ProofPhotoUrl);
        return Ok(created);
    }

    // ---- City Leaderboard & Streaks ----
    [HttpGet("leaderboard")]
    public async Task<IActionResult> GetLeaderboard([FromQuery] int limit = 25)
        => Ok(await community.GetLeaderboardAsync(limit));
}

public record CreateQuestionDto(
    string UserId,
    string? UserName,
    string Title,
    string? Details,
    string? Category,
    string? Location,
    double? RadiusKm);

public record CreateAnswerDto(
    string UserId,
    string? UserName,
    string AnswerText,
    string? TaggedEntityId,
    string? TaggedEntityName,
    string? TaggedEntityCategory,
    double? TaggedEntityRating);

public record CreateAlertDto(
    string UserId,
    string? UserName,
    string Title,
    string? Details,
    string? AlertType,
    string? Severity,
    string? Location,
    string? EntityId,
    string? EntityName,
    string? ProofPhotoUrl);

public record CreateOwnerResponseDto(
    string EntityId,
    string ResponderUserId,
    string? ResponderName,
    string? RoleLabel,
    string ResponseText,
    string? ProofPhotoUrl);
