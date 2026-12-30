namespace Rating.API.Services;

public class DeviceRecord
{
    public string UserId { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public string? FcmTokenHash { get; set; }
    public string Platform { get; set; } = "Android";
    public string AppVersion { get; set; } = "1.0.1";
    public bool IsActive { get; set; } = true;
    public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class NicknameLockRecord
{
    public string UserId { get; set; } = string.Empty;
    public string Nickname { get; set; } = string.Empty;
    public bool IsLocked { get; set; } = true;
    public DateTime LockedAt { get; set; } = DateTime.UtcNow;
}

public class LikeRecord
{
    public string LikeId { get; set; } = Guid.NewGuid().ToString("N");
    public string TargetType { get; set; } = string.Empty; // REVIEW, ISSUE, ENTITY, COMMENT
    public string TargetId { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class CommentRecord
{
    public string CommentId { get; set; } = Guid.NewGuid().ToString("N");
    public string TargetType { get; set; } = string.Empty; // REVIEW, ISSUE, ENTITY
    public string TargetId { get; set; } = string.Empty;
    public string? ParentCommentId { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string? UserNickname { get; set; }
    public string CommentText { get; set; } = string.Empty;
    public string? MediaUrl { get; set; }
    public string? AttachmentName { get; set; }
    public string? AttachmentType { get; set; } // IMAGE, VIDEO, FILE
    public int LikesCount { get; set; }
    public Dictionary<string, List<string>> Reactions { get; set; } = new();
    public bool IsDeleted { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class IssueVerificationRecord
{
    public string VerificationId { get; set; } = Guid.NewGuid().ToString("N");
    public string IssueId { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string Verdict { get; set; } = "FIXED"; // FIXED, NOT_FIXED, PARTIALLY_FIXED
    public string? Notes { get; set; }
    public string? ProofPhotoUrl { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class NotificationRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string UserId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string DetailMessage { get; set; } = string.Empty;
    public string Type { get; set; } = "GENERAL"; // RATING, REPORT, LIKE, COMMENT, ISSUE_VERIFY, REPUTATION
    public string? ActorUserId { get; set; }
    public string? ActorName { get; set; }
    public string? TargetType { get; set; }
    public string? TargetId { get; set; }
    public string? Location { get; set; }
    public int? PointsDelta { get; set; }
    public bool IsRead { get; set; }
    public DateTime? ReadAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class IssueVerificationSummary
{
    public string IssueId { get; set; } = string.Empty;
    public int TotalVerifications { get; set; }
    public int FixedVotes { get; set; }
    public int NotFixedVotes { get; set; }
    public int PartialVotes { get; set; }
    public double FixedPercent { get; set; }
    public List<IssueVerificationRecord> Verifications { get; set; } = new();
}

public class TrustScoreBreakdown
{
    public string UserId { get; set; } = string.Empty;
    public int TrustScore { get; set; }
    public int BaseScore { get; set; } = 100;
    public int IssuesReported { get; set; }
    public int IssuesFixed { get; set; }
    public int CommentsGiven { get; set; }
    public int CommentsReceived { get; set; }
    public int CommentsActivity { get; set; }
    public int LikesReceived { get; set; }
    public int PositiveIssueResponses { get; set; }
    public int VerificationsGiven { get; set; }
    public int LikesAndCommentsGiven { get; set; }
    public bool IsTrustedUser { get; set; }
    public string Tier { get; set; } = "Active Member";
}

public interface IEngagementService
{
    Task<DeviceRecord> RegisterDeviceAsync(string userId, string deviceId, string? rawFcmToken, string platform, string appVersion);
    Task<List<DeviceRecord>> GetUserDevicesAsync(string userId);

    Task<(bool Success, string? Error, NicknameLockRecord? Record)> LockNicknameAsync(string userId, string nickname);
    Task<NicknameLockRecord?> GetNicknameLockAsync(string userId);

    Task<(bool Liked, int TotalLikes)> ToggleLikeAsync(string targetType, string targetId, string userId, string userName, string? ownerUserId, string? targetTitle);
    Task<(int TotalLikes, List<LikeRecord> Likes)> GetLikesAsync(string targetType, string targetId);

    Task<CommentRecord> AddCommentAsync(string targetType, string targetId, string? parentCommentId, string userId, string userName, string commentText, string? ownerUserId, string? targetTitle, string? mediaUrl = null, string? attachmentName = null, string? attachmentType = null);
    Task<List<CommentRecord>> GetCommentsAsync(string targetType, string targetId);
    Task<CommentRecord?> ToggleCommentReactionAsync(string commentId, string userId, string emoji);

    Task<IssueVerificationRecord> VerifyIssueAsync(string issueId, string userId, string userName, string verdict, string? notes, string? proofPhotoUrl, double? latitude, double? longitude, string? reporterUserId, string? issueTitle);
    Task<IssueVerificationSummary> GetIssueVerificationsAsync(string issueId);

    Task<NotificationRecord> CreateNotificationAsync(NotificationRecord notification, bool sendPush = true);
    Task<List<NotificationRecord>> GetNotificationsAsync(string userId);
    Task<bool> MarkNotificationReadAsync(string userId, string notificationId);
    Task<int> MarkAllNotificationsReadAsync(string userId);

    Task<TrustScoreBreakdown> CalculateTrustScoreAsync(string userId);
}
