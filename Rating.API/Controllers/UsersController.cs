using Microsoft.AspNetCore.Mvc;
using Rating.API.Models;
using Rating.API.Services;

namespace Rating.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class UsersController : ControllerBase
{
    private readonly ISpannerService _spannerService;
    private readonly IEngagementService _engagementService;
    private readonly IBigQueryWriter _bq;

    public UsersController(ISpannerService spannerService, IEngagementService engagementService, IBigQueryWriter bq)
    {
        _spannerService = spannerService;
        _engagementService = engagementService;
        _bq = bq;
    }

    [HttpGet("{userId}")]
    public async Task<ActionResult<UserProfile>> GetProfile(string userId)
    {
        var profile = await _spannerService.GetUserProfileAsync(userId);
        try
        {
            var notifs = await _engagementService.GetNotificationsAsync(userId);
            var trust = await _engagementService.CalculateTrustScoreAsync(userId);
            var ratingCount = notifs.Count(n => string.Equals(n.Type, "RATING", StringComparison.OrdinalIgnoreCase));
            var likeCount = notifs.Count(n => string.Equals(n.Type, "LIKE", StringComparison.OrdinalIgnoreCase));
            var liveReviews = Math.Max(profile.VerifiedReviewsCount ?? 0, ratingCount);
            var liveHelpful = Math.Max(profile.HelpfulVotesCount ?? 0, likeCount);
            profile.VerifiedReviewsCount = liveReviews;
            profile.HelpfulVotesCount = liveHelpful;
            profile.ReputationScore = Math.Max(profile.ReputationScore ?? 100, trust.TrustScore);

            var activityBadges = new List<string>();
            if (trust.IsTrustedUser) activityBadges.Add("Trusted User");
            if (trust.IssuesReported > 0) activityBadges.Add("Issue Reporter");
            if (trust.IssuesFixed > 0 || trust.VerificationsGiven > 0) activityBadges.Add("Issue Fixer");
            if (trust.CommentsActivity > 0) activityBadges.Add("Active Commenter");
            if (liveReviews > 0) activityBadges.Add("Community Reviewer");
            if (activityBadges.Count == 0) activityBadges.Add("Community Member");
            profile.Badges = activityBadges;
        }
        catch { }
        return Ok(profile);
    }

    [HttpPost]
    public async Task<ActionResult<UserProfile>> CreateUser([FromBody] UserProfile profile)
    {
        if (string.IsNullOrEmpty(profile.UserId))
        {
            profile.UserId = Guid.NewGuid().ToString("N");
        }
        var created = await _spannerService.UpdateUserProfileAsync(profile);
        var clientIp = Request.Headers["X-Forwarded-For"].FirstOrDefault()?.Split(',').FirstOrDefault()?.Trim()
            ?? HttpContext.Connection.RemoteIpAddress?.ToString()
            ?? "unknown";
        var deviceInfo = Request.Headers["X-Device-Info"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(deviceInfo)) deviceInfo = Request.Headers.UserAgent.ToString();
        var locationLabel = Request.Headers["X-User-Location"].FirstOrDefault() ?? "";
        var sessionId = Guid.NewGuid().ToString("N");

        _ = _bq.InsertRowAsync("rating_raw", "user_profiles", new Dictionary<string, object?>
        {
            ["user_id"] = created.UserId,
            ["firebase_uid"] = created.UserId,
            ["full_name"] = created.FullName ?? "Community Member",
            ["email"] = created.Email,
            ["phone_number"] = created.PhoneNumber,
            ["photo_url"] = created.PhotoUrl,
            ["login_provider"] = "GOOGLE",
            ["role"] = "USER",
            ["reputation_score"] = created.ReputationScore ?? 100L,
            ["verified_reviews_count"] = created.VerifiedReviewsCount ?? 0L,
            ["helpful_votes_count"] = created.HelpfulVotesCount ?? 0L,
            ["is_verified"] = created.IsVerified ?? true,
            ["is_blocked"] = false,
            ["nickname"] = created.Nickname,
            ["nickname_is_locked"] = created.NicknameIsLocked,
            ["nickname_locked_at"] = created.NicknameLockedAt,
        }, created.UserId, "USER_LOGIN_SYNC");

        _ = _bq.InsertRowAsync("rating_raw", "security_sessions", new Dictionary<string, object?>
        {
            ["session_id"] = sessionId,
            ["user_id"] = created.UserId,
            ["email"] = created.Email,
            ["auth_type"] = "GOOGLE_FIREBASE",
            ["action"] = "LOGIN_SUCCESS",
            ["ip_address"] = clientIp,
            ["device_info"] = string.IsNullOrWhiteSpace(locationLabel) ? deviceInfo : $"{deviceInfo} | {locationLabel}",
        }, created.UserId, "LOGIN_SUCCESS");

        Response.Headers["X-Session-Id"] = sessionId;
        Response.Headers["X-Client-Ip"] = clientIp;
        return CreatedAtAction(nameof(GetProfile), new { userId = created.UserId }, created);
    }

    [HttpPut("{userId}")]
    public async Task<ActionResult<UserProfile>> UpdateProfile(string userId, [FromBody] UserProfile profile)
    {
        profile.UserId = userId;
        var updated = await _spannerService.UpdateUserProfileAsync(profile);

        _ = _bq.InsertRowAsync("rating_raw", "user_profiles", new Dictionary<string, object?>
        {
            ["user_id"] = updated.UserId,
            ["firebase_uid"] = updated.UserId,
            ["full_name"] = updated.FullName ?? "Community Member",
            ["email"] = updated.Email,
            ["phone_number"] = updated.PhoneNumber,
            ["photo_url"] = updated.PhotoUrl,
            ["role"] = "USER",
            ["reputation_score"] = updated.ReputationScore ?? 0L,
            ["verified_reviews_count"] = updated.VerifiedReviewsCount ?? 0L,
            ["helpful_votes_count"] = updated.HelpfulVotesCount ?? 0L,
            ["is_verified"] = updated.IsVerified ?? true,
            ["is_blocked"] = false,
            ["nickname"] = updated.Nickname,
            ["nickname_is_locked"] = updated.NicknameIsLocked,
            ["nickname_locked_at"] = updated.NicknameLockedAt,
        }, updated.UserId, "PROFILE_UPDATED");

        return Ok(updated);
    }
}
