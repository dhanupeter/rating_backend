using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Rating.API.Services;

public class EngagementService : IEngagementService
{
    private readonly ISpannerService _spanner;
    private readonly INotificationService _notificationService;
    private readonly IBigQueryWriter _bq;
    private readonly ILogger<EngagementService> _logger;
    private readonly object _lock = new();
    private readonly string _storePath;
    private EngagementStore _store;

    private class EngagementStore
    {
        public List<DeviceRecord> Devices { get; set; } = new();
        public List<NicknameLockRecord> Nicknames { get; set; } = new();
        public List<LikeRecord> Likes { get; set; } = new();
        public List<CommentRecord> Comments { get; set; } = new();
        public List<IssueVerificationRecord> Verifications { get; set; } = new();
        public List<NotificationRecord> Notifications { get; set; } = new();
    }

    public EngagementService(ISpannerService spanner, INotificationService notificationService, IBigQueryWriter bq, ILogger<EngagementService> logger)
    {
        _spanner = spanner;
        _notificationService = notificationService;
        _bq = bq;
        _logger = logger;

        var dataDir = Path.Combine(AppContext.BaseDirectory, "data");
        Directory.CreateDirectory(dataDir);
        _storePath = Path.Combine(dataDir, "engagement_store.json");
        _store = LoadStore();
    }

    private EngagementStore LoadStore()
    {
        try
        {
            if (File.Exists(_storePath))
            {
                var json = File.ReadAllText(_storePath);
                return JsonSerializer.Deserialize<EngagementStore>(json) ?? new EngagementStore();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load engagement store, initializing fresh store");
        }
        return new EngagementStore();
    }

    private void SaveStoreLocked()
    {
        try
        {
            var tmp = $"{_storePath}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_store));
            File.Move(tmp, _storePath, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist engagement store");
        }
    }

    private static string? HashToken(string? rawToken)
    {
        if (string.IsNullOrWhiteSpace(rawToken)) return null;
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken.Trim()));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public Task<DeviceRecord> RegisterDeviceAsync(string userId, string deviceId, string? rawFcmToken, string platform, string appVersion)
    {
        DeviceRecord record;
        lock (_lock)
        {
            var existing = _store.Devices.FirstOrDefault(d =>
                string.Equals(d.UserId, userId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(d.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));

            var tokenHash = HashToken(rawFcmToken);
            if (existing != null)
            {
                if (!string.IsNullOrEmpty(tokenHash)) existing.FcmTokenHash = tokenHash;
                existing.Platform = string.IsNullOrWhiteSpace(platform) ? existing.Platform : platform;
                existing.AppVersion = string.IsNullOrWhiteSpace(appVersion) ? existing.AppVersion : appVersion;
                existing.IsActive = true;
                existing.LastSeenAt = DateTime.UtcNow;
                record = existing;
            }
            else
            {
                record = new DeviceRecord
                {
                    UserId = userId,
                    DeviceId = deviceId,
                    FcmTokenHash = tokenHash,
                    Platform = string.IsNullOrWhiteSpace(platform) ? "Android" : platform,
                    AppVersion = string.IsNullOrWhiteSpace(appVersion) ? "1.0.1" : appVersion,
                    IsActive = true,
                    LastSeenAt = DateTime.UtcNow,
                    CreatedAt = DateTime.UtcNow,
                };
                _store.Devices.Add(record);
            }
            SaveStoreLocked();
        }
        _ = _bq.InsertRowAsync("rating_raw", "user_devices", new Dictionary<string, object?>
        {
            ["user_id"] = record.UserId,
            ["device_id"] = record.DeviceId,
            ["fcm_token_hash"] = record.FcmTokenHash,
            ["platform"] = record.Platform,
            ["app_version"] = record.AppVersion,
            ["is_active"] = record.IsActive,
            ["last_seen_at"] = record.LastSeenAt,
        }, record.UserId, "DEVICE_REGISTERED");
        return Task.FromResult(record);
    }

    public Task<List<DeviceRecord>> GetUserDevicesAsync(string userId)
    {
        lock (_lock)
        {
            var items = _store.Devices
                .Where(d => string.Equals(d.UserId, userId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(d => d.LastSeenAt)
                .ToList();
            return Task.FromResult(items);
        }
    }

    public Task<(bool Success, string? Error, NicknameLockRecord? Record)> LockNicknameAsync(string userId, string nickname)
    {
        var clean = (nickname ?? string.Empty).Trim();
        if (clean.Length < 3 || clean.Length > 24)
        {
            return Task.FromResult<(bool, string?, NicknameLockRecord?)>((false, "Nickname must be between 3 and 24 characters.", null));
        }

        lock (_lock)
        {
            var existingForUser = _store.Nicknames.FirstOrDefault(n =>
                string.Equals(n.UserId, userId, StringComparison.OrdinalIgnoreCase));

            if (existingForUser != null && existingForUser.IsLocked)
            {
                if (string.Equals(existingForUser.Nickname, clean, StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult<(bool, string?, NicknameLockRecord?)>((true, null, existingForUser));
                }
                return Task.FromResult<(bool, string?, NicknameLockRecord?)>((false, $"Your nickname is permanently locked as '{existingForUser.Nickname}'.", existingForUser));
            }

            var taken = _store.Nicknames.Any(n =>
                !string.Equals(n.UserId, userId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(n.Nickname, clean, StringComparison.OrdinalIgnoreCase));

            if (taken)
            {
                return Task.FromResult<(bool, string?, NicknameLockRecord?)>((false, $"Nickname '{clean}' is already taken.", null));
            }

            var record = new NicknameLockRecord
            {
                UserId = userId,
                Nickname = clean,
                IsLocked = true,
                LockedAt = DateTime.UtcNow,
            };
            _store.Nicknames.Add(record);
            SaveStoreLocked();
            _ = _bq.InsertRowAsync("rating_raw", "user_profiles", new Dictionary<string, object?>
            {
                ["user_id"] = record.UserId,
                ["firebase_uid"] = record.UserId,
                ["full_name"] = record.Nickname,
                ["reputation_score"] = 0L,
                ["verified_reviews_count"] = 0L,
                ["helpful_votes_count"] = 0L,
                ["is_verified"] = true,
                ["nickname"] = record.Nickname,
                ["nickname_is_locked"] = true,
                ["nickname_locked_at"] = record.LockedAt,
            }, record.UserId, "NICKNAME_LOCKED");
            return Task.FromResult<(bool, string?, NicknameLockRecord?)>((true, null, record));
        }
    }

    public Task<NicknameLockRecord?> GetNicknameLockAsync(string userId)
    {
        lock (_lock)
        {
            var rec = _store.Nicknames.FirstOrDefault(n =>
                string.Equals(n.UserId, userId, StringComparison.OrdinalIgnoreCase));
            return Task.FromResult(rec);
        }
    }

    public async Task<(bool Liked, int TotalLikes)> ToggleLikeAsync(
        string targetType, string targetId, string userId, string userName, string? ownerUserId, string? targetTitle)
    {
        var typeNorm = targetType.Trim().ToUpperInvariant();
        bool liked;
        int total;

        lock (_lock)
        {
            var existing = _store.Likes.FirstOrDefault(l =>
                l.TargetType == typeNorm &&
                l.TargetId == targetId &&
                string.Equals(l.UserId, userId, StringComparison.OrdinalIgnoreCase));

            if (existing != null)
            {
                _store.Likes.Remove(existing);
                liked = false;
            }
            else
            {
                _store.Likes.Add(new LikeRecord
                {
                    TargetType = typeNorm,
                    TargetId = targetId,
                    UserId = userId,
                    UserName = string.IsNullOrWhiteSpace(userName) ? "Community Member" : userName,
                    CreatedAt = DateTime.UtcNow,
                });
                liked = true;
            }

            total = _store.Likes.Count(l => l.TargetType == typeNorm && l.TargetId == targetId);
            SaveStoreLocked();
        }

        if (liked)
        {
            _ = _bq.InsertRowAsync("rating_raw", "likes", new Dictionary<string, object?>
            {
                ["like_id"] = Guid.NewGuid().ToString("N"),
                ["target_type"] = typeNorm,
                ["target_id"] = targetId,
                ["user_id"] = userId,
                ["user_name"] = userName,
            }, userId, "LIKED");
        }

        if (liked)
        {
            var notifyUserId = !string.IsNullOrWhiteSpace(ownerUserId) ? ownerUserId : userId;
            var isSelf = string.Equals(notifyUserId, userId, StringComparison.OrdinalIgnoreCase);
            var label = string.IsNullOrWhiteSpace(targetTitle) ? typeNorm.ToLowerInvariant() : targetTitle;
            await CreateNotificationAsync(new NotificationRecord
            {
                UserId = notifyUserId,
                Title = isSelf ? "Liked" : "New Like",
                Body = isSelf ? $"You liked {label}." : $"{userName} liked your {label}.",
                DetailMessage = isSelf ? $"You liked {label}." : $"{userName} liked your {label}.",
                Type = "LIKE",
                ActorUserId = userId,
                ActorName = userName,
                TargetType = typeNorm,
                TargetId = targetId,
            }, sendPush: !isSelf);

            // Also notify every other user who previously liked or commented on this post
            foreach (var participantId in GetPostParticipants(targetId, userId, notifyUserId))
            {
                await CreateNotificationAsync(new NotificationRecord
                {
                    UserId = participantId,
                    Title = "New Like on Post",
                    Body = $"{userName} also liked {label}.",
                    DetailMessage = $"{userName} also liked {label}.",
                    Type = "LIKE",
                    ActorUserId = userId,
                    ActorName = userName,
                    TargetType = typeNorm,
                    TargetId = targetId,
                }, sendPush: true);
            }
        }

        return (liked, total);
    }

    public Task<(int TotalLikes, List<LikeRecord> Likes)> GetLikesAsync(string targetType, string targetId)
    {
        var typeNorm = targetType.Trim().ToUpperInvariant();
        lock (_lock)
        {
            var likes = _store.Likes
                .Where(l => l.TargetType == typeNorm && l.TargetId == targetId)
                .OrderByDescending(l => l.CreatedAt)
                .ToList();
            return Task.FromResult((likes.Count, likes));
        }
    }

    public async Task<CommentRecord> AddCommentAsync(
        string targetType, string targetId, string? parentCommentId, string userId, string userName, string commentText, string? ownerUserId, string? targetTitle,
        string? mediaUrl = null, string? attachmentName = null, string? attachmentType = null)
    {
        var typeNorm = targetType.Trim().ToUpperInvariant();
        CommentRecord comment;
        lock (_lock)
        {
            var nick = _store.Nicknames.FirstOrDefault(n =>
                string.Equals(n.UserId, userId, StringComparison.OrdinalIgnoreCase))?.Nickname;

            comment = new CommentRecord
            {
                TargetType = typeNorm,
                TargetId = targetId,
                ParentCommentId = string.IsNullOrWhiteSpace(parentCommentId) ? null : parentCommentId,
                UserId = userId,
                UserName = string.IsNullOrWhiteSpace(userName) ? "Community Member" : userName,
                UserNickname = nick,
                CommentText = commentText.Trim(),
                MediaUrl = string.IsNullOrWhiteSpace(mediaUrl) ? null : mediaUrl.Trim(),
                AttachmentName = string.IsNullOrWhiteSpace(attachmentName) ? null : attachmentName.Trim(),
                AttachmentType = string.IsNullOrWhiteSpace(attachmentType) ? null : attachmentType.Trim().ToUpperInvariant(),
                CreatedAt = DateTime.UtcNow,
            };
            _store.Comments.Add(comment);
            SaveStoreLocked();
        }

        var summaryText = !string.IsNullOrWhiteSpace(comment.CommentText)
            ? comment.CommentText
            : !string.IsNullOrWhiteSpace(comment.AttachmentName)
                ? $"[Attachment: {comment.AttachmentName}]"
                : "[Attachment]";

        _ = _bq.InsertRowAsync("rating_raw", "comments", new Dictionary<string, object?>
        {
            ["comment_id"] = comment.CommentId,
            ["target_type"] = comment.TargetType,
            ["target_id"] = comment.TargetId,
            ["parent_comment_id"] = comment.ParentCommentId,
            ["user_id"] = comment.UserId,
            ["user_name"] = comment.UserName,
            ["user_nickname"] = comment.UserNickname,
            ["comment_text"] = summaryText,
            ["likes_count"] = 0L,
            ["is_deleted"] = false,
        }, comment.UserId, "COMMENT_ADDED");

        {
            var notifyUserId = !string.IsNullOrWhiteSpace(ownerUserId) ? ownerUserId : userId;
            var isSelf = string.Equals(notifyUserId, userId, StringComparison.OrdinalIgnoreCase);
            var label = string.IsNullOrWhiteSpace(targetTitle) ? typeNorm.ToLowerInvariant() : targetTitle;
            await CreateNotificationAsync(new NotificationRecord
            {
                UserId = notifyUserId,
                Title = isSelf ? "Comment Posted" : "New Comment",
                Body = isSelf
                    ? $"You commented on {label}."
                    : $"{comment.UserNickname ?? comment.UserName} commented on your {label}.",
                DetailMessage = summaryText,
                Type = "COMMENT",
                ActorUserId = userId,
                ActorName = comment.UserNickname ?? comment.UserName,
                TargetType = typeNorm,
                TargetId = targetId,
            }, sendPush: !isSelf);

            // Also notify every other user who previously liked or commented on this post
            var actorDisplay = comment.UserNickname ?? comment.UserName;
            foreach (var participantId in GetPostParticipants(targetId, userId, notifyUserId))
            {
                await CreateNotificationAsync(new NotificationRecord
                {
                    UserId = participantId,
                    Title = "New Comment on Post",
                    Body = $"{actorDisplay} also commented on {label}.",
                    DetailMessage = comment.CommentText,
                    Type = "COMMENT",
                    ActorUserId = userId,
                    ActorName = actorDisplay,
                    TargetType = typeNorm,
                    TargetId = targetId,
                }, sendPush: true);
            }
        }

        return comment;
    }

    private List<string> GetPostParticipants(string targetId, string actorUserId, string alreadyNotifiedUserId)
    {
        lock (_lock)
        {
            var users = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var l in _store.Likes.Where(x => x.TargetId == targetId))
            {
                if (!string.IsNullOrWhiteSpace(l.UserId)) users.Add(l.UserId);
            }
            foreach (var c in _store.Comments.Where(x => x.TargetId == targetId && !x.IsDeleted))
            {
                if (!string.IsNullOrWhiteSpace(c.UserId)) users.Add(c.UserId);
            }
            users.Remove(actorUserId);
            if (!string.IsNullOrWhiteSpace(alreadyNotifiedUserId)) users.Remove(alreadyNotifiedUserId);
            return users.ToList();
        }
    }

    public Task<List<CommentRecord>> GetCommentsAsync(string targetType, string targetId)
    {
        var typeNorm = targetType.Trim().ToUpperInvariant();
        lock (_lock)
        {
            var list = _store.Comments
                .Where(c => c.TargetType == typeNorm && c.TargetId == targetId && !c.IsDeleted)
                .OrderByDescending(c => c.CreatedAt)
                .ToList();
            return Task.FromResult(list);
        }
    }

    public Task<CommentRecord?> ToggleCommentReactionAsync(string commentId, string userId, string emoji)
    {
        var cleanEmoji = string.IsNullOrWhiteSpace(emoji) ? "👍" : emoji.Trim();
        lock (_lock)
        {
            var comment = _store.Comments.FirstOrDefault(c => c.CommentId == commentId && !c.IsDeleted);
            if (comment == null) return Task.FromResult<CommentRecord?>(null);
            comment.Reactions ??= new Dictionary<string, List<string>>();
            if (!comment.Reactions.TryGetValue(cleanEmoji, out var users))
            {
                users = new List<string>();
                comment.Reactions[cleanEmoji] = users;
            }
            var existing = users.FirstOrDefault(u => string.Equals(u, userId, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                users.Remove(existing);
                if (users.Count == 0) comment.Reactions.Remove(cleanEmoji);
            }
            else
            {
                users.Add(userId);
            }
            comment.LikesCount = comment.Reactions.Values.Sum(v => v.Count);
            SaveStoreLocked();
            return Task.FromResult<CommentRecord?>(comment);
        }
    }

    public async Task<IssueVerificationRecord> VerifyIssueAsync(
        string issueId, string userId, string userName, string verdict, string? notes,
        string? proofPhotoUrl, double? latitude, double? longitude, string? reporterUserId, string? issueTitle)
    {
        var verdictNorm = verdict.Trim().ToUpperInvariant();
        if (verdictNorm != "FIXED" && verdictNorm != "NOT_FIXED" && verdictNorm != "PARTIALLY_FIXED")
        {
            verdictNorm = "NOT_FIXED";
        }

        IssueVerificationRecord record;
        lock (_lock)
        {
            record = new IssueVerificationRecord
            {
                IssueId = issueId,
                UserId = userId,
                UserName = string.IsNullOrWhiteSpace(userName) ? "Community Member" : userName,
                Verdict = verdictNorm,
                Notes = notes?.Trim(),
                ProofPhotoUrl = proofPhotoUrl,
                Latitude = latitude,
                Longitude = longitude,
                CreatedAt = DateTime.UtcNow,
            };
            _store.Verifications.Add(record);
            SaveStoreLocked();
        }

        _ = _bq.InsertRowAsync("rating_raw", "issue_verifications", new Dictionary<string, object?>
        {
            ["verification_id"] = record.VerificationId,
            ["issue_id"] = record.IssueId,
            ["user_id"] = record.UserId,
            ["user_name"] = record.UserName,
            ["verdict"] = record.Verdict,
            ["notes"] = record.Notes,
            ["proof_photo_url"] = record.ProofPhotoUrl,
            ["latitude"] = record.Latitude,
            ["longitude"] = record.Longitude,
        }, record.UserId, "ISSUE_VERIFIED");

        if (!string.IsNullOrWhiteSpace(reporterUserId) &&
            !string.Equals(reporterUserId, userId, StringComparison.OrdinalIgnoreCase))
        {
            var label = verdictNorm.Replace('_', ' ');
            var titleText = string.IsNullOrWhiteSpace(issueTitle) ? "your reported issue" : issueTitle;
            await CreateNotificationAsync(new NotificationRecord
            {
                UserId = reporterUserId,
                Title = $"Issue Review: {label}",
                Body = $"{record.UserName} marked \"{titleText}\" as {label}.",
                DetailMessage = string.IsNullOrWhiteSpace(notes) ? $"Marked as {label} by community." : notes!,
                Type = "ISSUE_VERIFY",
                ActorUserId = userId,
                ActorName = record.UserName,
                TargetType = "ISSUE",
                TargetId = issueId,
            });
        }

        return record;
    }

    public Task<IssueVerificationSummary> GetIssueVerificationsAsync(string issueId)
    {
        lock (_lock)
        {
            var list = _store.Verifications
                .Where(v => v.IssueId == issueId)
                .OrderByDescending(v => v.CreatedAt)
                .ToList();

            var fixedCount = list.Count(v => v.Verdict == "FIXED");
            var notFixedCount = list.Count(v => v.Verdict == "NOT_FIXED");
            var partialCount = list.Count(v => v.Verdict == "PARTIALLY_FIXED");
            var pct = list.Count == 0 ? 0.0 : Math.Round(fixedCount * 100.0 / list.Count, 1);

            return Task.FromResult(new IssueVerificationSummary
            {
                IssueId = issueId,
                TotalVerifications = list.Count,
                FixedVotes = fixedCount,
                NotFixedVotes = notFixedCount,
                PartialVotes = partialCount,
                FixedPercent = pct,
                Verifications = list,
            });
        }
    }

    public async Task<NotificationRecord> CreateNotificationAsync(NotificationRecord notification, bool sendPush = true)
    {
        lock (_lock)
        {
            notification.Id = string.IsNullOrWhiteSpace(notification.Id) ? Guid.NewGuid().ToString("N") : notification.Id;
            notification.CreatedAt = DateTime.UtcNow;
            _store.Notifications.Add(notification);
            SaveStoreLocked();
        }

        _ = _bq.InsertRowAsync("rating_raw", "notifications", new Dictionary<string, object?>
        {
            ["notification_id"] = notification.Id,
            ["user_id"] = notification.UserId,
            ["title"] = notification.Title,
            ["message"] = notification.Body,
            ["notification_type"] = notification.Type,
            ["is_read"] = notification.IsRead,
            ["actor_user_id"] = notification.ActorUserId,
            ["actor_name"] = notification.ActorName,
            ["target_type"] = notification.TargetType,
            ["target_id"] = notification.TargetId,
        }, notification.ActorUserId ?? "api-system", "NOTIFICATION_CREATED");

        if (sendPush && !string.IsNullOrWhiteSpace(notification.UserId))
        {
            try
            {
                await _notificationService.SendPushNotificationAsync(
                    title: notification.Title,
                    body: notification.Body,
                    topic: $"user_{notification.UserId}",
                    data: new Dictionary<string, string>
                    {
                        ["notificationId"] = notification.Id,
                        ["type"] = notification.Type,
                        ["targetType"] = notification.TargetType ?? string.Empty,
                        ["targetId"] = notification.TargetId ?? string.Empty,
                    }
                );
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Push delivery skipped for notification {Id}", notification.Id);
            }
        }

        return notification;
    }

    public Task<List<NotificationRecord>> GetNotificationsAsync(string userId)
    {
        lock (_lock)
        {
            var list = _store.Notifications
                .Where(n => string.Equals(n.UserId, userId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(n => n.CreatedAt)
                .Take(100)
                .ToList();
            return Task.FromResult(list);
        }
    }

    public Task<bool> MarkNotificationReadAsync(string userId, string notificationId)
    {
        lock (_lock)
        {
            var item = _store.Notifications.FirstOrDefault(n =>
                n.Id == notificationId &&
                string.Equals(n.UserId, userId, StringComparison.OrdinalIgnoreCase));
            if (item == null) return Task.FromResult(false);
            item.IsRead = true;
            item.ReadAt = DateTime.UtcNow;
            SaveStoreLocked();
            return Task.FromResult(true);
        }
    }

    public Task<int> MarkAllNotificationsReadAsync(string userId)
    {
        lock (_lock)
        {
            var count = 0;
            foreach (var n in _store.Notifications.Where(n =>
                string.Equals(n.UserId, userId, StringComparison.OrdinalIgnoreCase) && !n.IsRead))
            {
                n.IsRead = true;
                n.ReadAt = DateTime.UtcNow;
                count++;
            }
            if (count > 0) SaveStoreLocked();
            return Task.FromResult(count);
        }
    }

    public async Task<TrustScoreBreakdown> CalculateTrustScoreAsync(string userId)
    {
        var issuesReported = 0;
        var issuesFixed = 0;
        try
        {
            var issues = await _spanner.GetAllIssuesAsync();
            foreach (var iss in issues)
            {
                if (!string.Equals(iss.ReportedByUserId, userId, StringComparison.OrdinalIgnoreCase))
                    continue;
                issuesReported++;
                if (string.Equals(iss.Status, "Fixed", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(iss.Status, "Resolved", StringComparison.OrdinalIgnoreCase))
                {
                    issuesFixed++;
                }
            }
        }
        catch { }

        lock (_lock)
        {
            var likesGiven = _store.Likes.Count(l => string.Equals(l.UserId, userId, StringComparison.OrdinalIgnoreCase));
            var commentsGiven = _store.Comments.Count(c => !c.IsDeleted && string.Equals(c.UserId, userId, StringComparison.OrdinalIgnoreCase));
            var fixedChecksGiven = _store.Verifications.Count(v => string.Equals(v.UserId, userId, StringComparison.OrdinalIgnoreCase));

            var likesReceived = _store.Notifications.Count(n =>
                string.Equals(n.UserId, userId, StringComparison.OrdinalIgnoreCase) && n.Type == "LIKE");
            var commentsReceived = _store.Notifications.Count(n =>
                string.Equals(n.UserId, userId, StringComparison.OrdinalIgnoreCase) && n.Type == "COMMENT");
            var positiveIssueResponses = _store.Notifications.Count(n =>
                string.Equals(n.UserId, userId, StringComparison.OrdinalIgnoreCase) &&
                n.Type == "ISSUE_VERIFY" &&
                (n.Title.Contains("FIXED", StringComparison.OrdinalIgnoreCase) && !n.Title.Contains("NOT", StringComparison.OrdinalIgnoreCase)));

            var resolvedActivity = issuesFixed + positiveIssueResponses;
            var commentsActivity = commentsGiven + commentsReceived;

            const int baseScore = 100;
            var total = baseScore
                + (issuesReported * 15)
                + (issuesFixed * 25)
                + (positiveIssueResponses * 12)
                + (fixedChecksGiven * 15)
                + (commentsGiven * 6)
                + (commentsReceived * 8)
                + (likesReceived * 4)
                + (likesGiven * 2);

            var isTrustedUser = total >= 160 || (issuesReported + resolvedActivity + fixedChecksGiven + commentsGiven) >= 3;

            var tier = total >= 500 ? "Platinum Trusted"
                : total >= 300 ? "Gold Trusted"
                : isTrustedUser ? "Trusted User"
                : "Active Member";

            return new TrustScoreBreakdown
            {
                UserId = userId,
                TrustScore = total,
                BaseScore = baseScore,
                IssuesReported = issuesReported,
                IssuesFixed = Math.Max(issuesFixed, positiveIssueResponses),
                CommentsGiven = commentsGiven,
                CommentsReceived = commentsReceived,
                CommentsActivity = commentsActivity,
                LikesReceived = likesReceived,
                PositiveIssueResponses = positiveIssueResponses,
                VerificationsGiven = fixedChecksGiven,
                LikesAndCommentsGiven = likesGiven + commentsGiven,
                IsTrustedUser = isTrustedUser,
                Tier = tier,
            };
        }
    }
}
