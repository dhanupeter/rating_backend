using Microsoft.AspNetCore.Mvc;
using Rating.API.Services;

namespace Rating.API.Controllers;

[ApiController]
[Route("api")]
public class EngagementController : ControllerBase
{
    private readonly IEngagementService _engagement;

    public EngagementController(IEngagementService engagement)
    {
        _engagement = engagement;
    }

    // ---- Devices ----
    [HttpPost("users/{userId}/devices")]
    public async Task<ActionResult<DeviceRecord>> RegisterDevice(string userId, [FromBody] RegisterDeviceRequest req)
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(req.DeviceId))
            return BadRequest(new { message = "userId and deviceId are required" });

        var record = await _engagement.RegisterDeviceAsync(
            userId, req.DeviceId, req.FcmToken, req.Platform ?? "Android", req.AppVersion ?? "1.0.1");
        return Ok(record);
    }

    [HttpGet("users/{userId}/devices")]
    public async Task<ActionResult<List<DeviceRecord>>> GetDevices(string userId)
    {
        return Ok(await _engagement.GetUserDevicesAsync(userId));
    }

    // ---- Server-Side Nickname Lock ----
    [HttpPut("users/{userId}/nickname")]
    public async Task<ActionResult> LockNickname(string userId, [FromBody] LockNicknameRequest req)
    {
        var (success, error, record) = await _engagement.LockNicknameAsync(userId, req.Nickname);
        if (!success) return Conflict(new { success = false, message = error, lockedNickname = record?.Nickname });
        return Ok(new { success = true, record });
    }

    [HttpGet("users/{userId}/nickname")]
    public async Task<ActionResult> GetNicknameLock(string userId)
    {
        var record = await _engagement.GetNicknameLockAsync(userId);
        if (record == null) return Ok(new { isLocked = false, nickname = (string?)null });
        return Ok(new { isLocked = record.IsLocked, nickname = record.Nickname, lockedAt = record.LockedAt });
    }

    // ---- Likes ----
    [HttpPost("likes")]
    public async Task<ActionResult> ToggleLike([FromBody] ToggleLikeRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.TargetType) || string.IsNullOrWhiteSpace(req.TargetId) || string.IsNullOrWhiteSpace(req.UserId))
            return BadRequest(new { message = "targetType, targetId, and userId are required" });

        var (liked, total) = await _engagement.ToggleLikeAsync(
            req.TargetType, req.TargetId, req.UserId, req.UserName ?? "Community Member", req.OwnerUserId, req.TargetTitle);
        return Ok(new { liked, totalLikes = total });
    }

    [HttpGet("likes")]
    public async Task<ActionResult> GetLikes([FromQuery] string targetType, [FromQuery] string targetId)
    {
        var (total, likes) = await _engagement.GetLikesAsync(targetType, targetId);
        return Ok(new { totalLikes = total, likes });
    }

    // ---- Comments ----
    [HttpPost("comments")]
    public async Task<ActionResult<CommentRecord>> AddComment([FromBody] AddCommentRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.TargetType) || string.IsNullOrWhiteSpace(req.TargetId) ||
            string.IsNullOrWhiteSpace(req.UserId) ||
            (string.IsNullOrWhiteSpace(req.CommentText) && string.IsNullOrWhiteSpace(req.MediaUrl)))
            return BadRequest(new { message = "targetType, targetId, userId, and commentText or mediaUrl are required" });

        var comment = await _engagement.AddCommentAsync(
            req.TargetType, req.TargetId, req.ParentCommentId, req.UserId,
            req.UserName ?? "Community Member", req.CommentText ?? string.Empty, req.OwnerUserId, req.TargetTitle,
            req.MediaUrl, req.AttachmentName, req.AttachmentType);
        return Ok(comment);
    }

    [HttpGet("comments")]
    public async Task<ActionResult<List<CommentRecord>>> GetComments(
        [FromQuery] string targetType,
        [FromQuery] string targetId,
        [FromQuery] int? page = null,
        [FromQuery] int? limit = null)
    {
        var list = await _engagement.GetCommentsAsync(targetType, targetId);
        if (limit.HasValue && limit.Value > 0)
        {
            var p = Math.Max(1, page ?? 1);
            var take = Math.Clamp(limit.Value, 1, 100);
            list = list.Skip((p - 1) * take).Take(take).ToList();
        }
        return Ok(list);
    }

    [HttpPost("comments/{commentId}/react")]
    public async Task<ActionResult<CommentRecord>> ReactComment(string commentId, [FromBody] ReactCommentRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.UserId) || string.IsNullOrWhiteSpace(req.Emoji))
            return BadRequest(new { message = "userId and emoji are required" });
        var updated = await _engagement.ToggleCommentReactionAsync(commentId, req.UserId, req.Emoji);
        if (updated == null) return NotFound(new { message = "Comment not found" });
        return Ok(updated);
    }

    // ---- Issue Fixed / Not Fixed Verifications ----
    [HttpPost("issues/{issueId}/verify")]
    public async Task<ActionResult<IssueVerificationRecord>> VerifyIssue(string issueId, [FromBody] VerifyIssueRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.UserId) || string.IsNullOrWhiteSpace(req.Verdict))
            return BadRequest(new { message = "userId and verdict (FIXED | NOT_FIXED | PARTIALLY_FIXED) are required" });

        var rec = await _engagement.VerifyIssueAsync(
            issueId, req.UserId, req.UserName ?? "Community Member", req.Verdict,
            req.Notes, req.ProofPhotoUrl, req.Latitude, req.Longitude, req.ReporterUserId, req.IssueTitle);
        return Ok(rec);
    }

    [HttpGet("issues/{issueId}/verifications")]
    public async Task<ActionResult<IssueVerificationSummary>> GetIssueVerifications(string issueId)
    {
        return Ok(await _engagement.GetIssueVerificationsAsync(issueId));
    }

    // ---- Dynamic Trust Score (Likes + Comments + Positive Responses + Verifications) ----
    [HttpGet("users/{userId}/trust-score")]
    public async Task<ActionResult<TrustScoreBreakdown>> GetTrustScore(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return BadRequest(new { message = "userId is required" });
        return Ok(await _engagement.CalculateTrustScoreAsync(userId));
    }
}

public class RegisterDeviceRequest
{
    public string DeviceId { get; set; } = string.Empty;
    public string? FcmToken { get; set; }
    public string? Platform { get; set; } = "Android";
    public string? AppVersion { get; set; } = "1.0.1";
}

public class LockNicknameRequest
{
    public string Nickname { get; set; } = string.Empty;
}

public class ToggleLikeRequest
{
    public string TargetType { get; set; } = string.Empty;
    public string TargetId { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string? UserName { get; set; }
    public string? OwnerUserId { get; set; }
    public string? TargetTitle { get; set; }
}

public class AddCommentRequest
{
    public string TargetType { get; set; } = string.Empty;
    public string TargetId { get; set; } = string.Empty;
    public string? ParentCommentId { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string? UserName { get; set; }
    public string? CommentText { get; set; }
    public string? MediaUrl { get; set; }
    public string? AttachmentName { get; set; }
    public string? AttachmentType { get; set; }
    public string? OwnerUserId { get; set; }
    public string? TargetTitle { get; set; }
}

public class VerifyIssueRequest
{
    public string UserId { get; set; } = string.Empty;
    public string? UserName { get; set; }
    public string Verdict { get; set; } = "FIXED";
    public string? Notes { get; set; }
    public string? ProofPhotoUrl { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string? ReporterUserId { get; set; }
    public string? IssueTitle { get; set; }
}

public class ReactCommentRequest
{
    public string UserId { get; set; } = string.Empty;
    public string Emoji { get; set; } = "👍";
}
