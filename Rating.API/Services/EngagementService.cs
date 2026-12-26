using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Rating.API.Services;

public class EngagementService : IEngagementService
{
    private readonly INotificationService _notificationService;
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

    public EngagementService(INotificationService notificationService, ILogger<EngagementService> logger)
    {
        _notificationService = notificationService;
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
            var json = JsonSerializer.Serialize(_store, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_storePath, json);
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

        if (liked && !string.IsNullOrWhiteSpace(ownerUserId) &&
            !string.Equals(ownerUserId, userId, StringComparison.OrdinalIgnoreCase))
        {
            var label = string.IsNullOrWhiteSpace(targetTitle) ? typeNorm.ToLowerInvariant() : targetTitle;
            await CreateNotificationAsync(new NotificationRecord
            {
                UserId = ownerUserId,
                Title = "New Like",
                Body = $"{userName} liked your {label}.",
                DetailMessage = $"{userName} liked your {label}.",
                Type = "LIKE",
                ActorUserId = userId,
                ActorName = userName,
                TargetType = typeNorm,
                TargetId = targetId,
            });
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
        string targetType, string targetId, string? parentCommentId, string userId, string userName, string commentText, string? ownerUserId, string? targetTitle)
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
                CreatedAt = DateTime.UtcNow,
            };
            _store.Comments.Add(comment);
            SaveStoreLocked();
        }

        if (!string.IsNullOrWhiteSpace(ownerUserId) &&
            !string.Equals(ownerUserId, userId, StringComparison.OrdinalIgnoreCase))
        {
            var label = string.IsNullOrWhiteSpace(targetTitle) ? typeNorm.ToLowerInvariant() : targetTitle;
            await CreateNotificationAsync(new NotificationRecord
            {
                UserId = ownerUserId,
                Title = "New Comment",
                Body = $"{comment.UserNickname ?? comment.UserName} commented on your {label}.",
                DetailMessage = comment.CommentText,
                Type = "COMMENT",
                ActorUserId = userId,
                ActorName = comment.UserNickname ?? comment.UserName,
                TargetType = typeNorm,
                TargetId = targetId,
            });
        }

        return comment;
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
                DetailMessage = string.IsNullOrWhiteSpace(notes) ? $"Verified as {label}." : notes!,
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
}
