using Microsoft.AspNetCore.Mvc;
using Rating.API.Services;

namespace Rating.API.Controllers;

[ApiController]
[Route("api")]
public class SocialController(SocialPlatformService social) : ControllerBase
{
    // ---- Saved Posts ----
    [HttpPost("saved-posts")]
    public IActionResult ToggleSave([FromBody] SavePostDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.UserId) || string.IsNullOrWhiteSpace(dto.TargetId))
            return BadRequest(new { message = "userId and targetId are required" });
        var (saved, total) = social.ToggleSave(dto.UserId, dto.TargetType ?? "ENTITY", dto.TargetId, dto.CollectionName);
        return Ok(new { saved, totalSaves = total });
    }

    [HttpGet("saved-posts")]
    public IActionResult GetSaved([FromQuery] string userId) => Ok(social.GetSavedPosts(userId));

    // ---- Follows (POST/ISSUE accepted immediately, USER starts PENDING for accept/decline) ----
    [HttpPost("follows")]
    public async Task<IActionResult> ToggleFollow([FromBody] FollowDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.FollowerUserId) || string.IsNullOrWhiteSpace(dto.TargetId))
            return BadRequest(new { message = "followerUserId and targetId are required" });
        if (dto.TargetType?.Equals("USER", StringComparison.OrdinalIgnoreCase) == true &&
            string.Equals(dto.FollowerUserId, dto.TargetId, StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "You cannot follow yourself" });

        var (following, status, record, count) = await social.ToggleFollowAsync(
            dto.FollowerUserId, dto.TargetType ?? "USER", dto.TargetId);
        return Ok(new { following, status, followersCount = count, record });
    }

    [HttpPut("follows/{followId}/respond")]
    public async Task<IActionResult> RespondFollow(string followId, [FromBody] FollowRespondDto dto)
    {
        var (ok, follow, conv) = await social.RespondToFollowAsync(followId, dto.Action ?? "ACCEPT");
        if (!ok) return NotFound(new { message = "Follow request not found or invalid action (ACCEPT|DECLINE|BLOCK)" });
        return Ok(new { success = true, follow, conversation = conv });
    }

    [HttpGet("follows")]
    public IActionResult GetFollowing([FromQuery] string userId, [FromQuery] string? targetType = null) =>
        Ok(social.GetFollowing(userId, targetType));

    [HttpGet("follows/requests")]
    public IActionResult GetPendingRequests([FromQuery] string userId) =>
        Ok(social.GetPendingFollowRequests(userId));

    // ---- Hide Review / Post (personal feed filter) ----
    [HttpPost("hidden-items")]
    public IActionResult HideItem([FromBody] HideItemDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.UserId) || string.IsNullOrWhiteSpace(dto.TargetId))
            return BadRequest(new { message = "userId and targetId are required" });
        return Ok(social.HideItem(dto.UserId, dto.TargetType ?? "REVIEW", dto.TargetId, dto.Reason));
    }

    [HttpGet("hidden-items")]
    public IActionResult GetHidden([FromQuery] string userId) => Ok(social.GetHiddenItems(userId));

    // ---- Violation Reports (auto-hide after 3 unique reporters) ----
    [HttpPost("reports")]
    public IActionResult SubmitReport([FromBody] SubmitReportDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.ReporterUserId) || string.IsNullOrWhiteSpace(dto.TargetId))
            return BadRequest(new { message = "reporterUserId and targetId are required" });
        var (report, count, autoHidden) = social.SubmitReport(
            dto.ReporterUserId, dto.TargetType ?? "REVIEW", dto.TargetId, dto.TargetOwnerUserId,
            dto.ViolationType ?? "OTHER", dto.Details, dto.ProofPhotoUrl);
        return Ok(new { report, uniqueReports = count, autoHidden });
    }

    [HttpGet("reports")]
    public IActionResult GetReports([FromQuery] string? status = null) => Ok(social.GetReports(status));

    [HttpPut("reports/{reportId}/resolve")]
    public IActionResult ResolveReport(string reportId, [FromBody] ResolveReportDto dto)
    {
        var updated = social.ResolveReport(reportId, dto.Status ?? "DISMISSED", dto.ReviewedBy ?? "admin", dto.ResolutionNote);
        if (updated == null) return NotFound(new { message = "Report not found" });
        return Ok(updated);
    }

    // ---- Follow-Accepted Direct Chat ----
    [HttpGet("chat/conversations")]
    public IActionResult GetConversations([FromQuery] string userId) => Ok(social.GetConversations(userId));

    [HttpGet("chat/conversations/{conversationId}/messages")]
    public IActionResult GetMessages(string conversationId, [FromQuery] int? page = null, [FromQuery] int? limit = null)
        => Ok(social.GetMessages(conversationId, page, limit));

    [HttpPost("chat/conversations/{conversationId}/messages")]
    public async Task<IActionResult> SendMessage(string conversationId, [FromBody] SendChatMessageDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.SenderUserId) || string.IsNullOrWhiteSpace(dto.ReceiverUserId))
            return BadRequest(new { message = "senderUserId and receiverUserId are required" });
        var (ok, error, msg) = await social.SendMessageAsync(
            conversationId, dto.SenderUserId, dto.ReceiverUserId, dto.MessageText,
            dto.MessageType ?? "TEXT", dto.MediaUrl, dto.SharedTargetId, dto.ReplyToMessageId, dto.ReplyPreview);
        if (!ok) return StatusCode(403, new { message = error });
        return Ok(msg);
    }

    [HttpPost("chat/conversations/{conversationId}/messages/{messageId}/react")]
    public IActionResult ReactToMessage(string conversationId, string messageId, [FromBody] ChatReactionDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.UserId) || string.IsNullOrWhiteSpace(dto.Emoji))
            return BadRequest(new { message = "userId and emoji are required" });
        var updated = social.ReactToMessage(conversationId, messageId, dto.UserId, dto.Emoji);
        if (updated == null) return NotFound(new { message = "Message not found" });
        return Ok(updated);
    }

    [HttpPost("chat/conversations/{conversationId}/read")]
    public IActionResult MarkConversationRead(string conversationId, [FromQuery] string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return BadRequest(new { message = "userId is required" });
        var marked = social.MarkConversationRead(conversationId, userId);
        return Ok(new { success = true, markedRead = marked });
    }
}

public record SavePostDto(string UserId, string? TargetType, string TargetId, string? CollectionName = null);
public record FollowDto(string FollowerUserId, string? TargetType, string TargetId);
public record FollowRespondDto(string? Action);
public record HideItemDto(string UserId, string? TargetType, string TargetId, string? Reason = null);
public record SubmitReportDto(string ReporterUserId, string? TargetType, string TargetId, string? TargetOwnerUserId, string? ViolationType, string? Details, string? ProofPhotoUrl = null);
public record ResolveReportDto(string? Status, string? ReviewedBy, string? ResolutionNote);
public record SendChatMessageDto(string SenderUserId, string ReceiverUserId, string? MessageText, string? MessageType = "TEXT", string? MediaUrl = null, string? SharedTargetId = null, string? ReplyToMessageId = null, string? ReplyPreview = null);
public record ChatReactionDto(string UserId, string Emoji);
