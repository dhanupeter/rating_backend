using System.Text.Json;

namespace Rating.API.Services;

public class SavedPostRecord
{
    public string SaveId { get; set; } = Guid.NewGuid().ToString("N");
    public string UserId { get; set; } = string.Empty;
    public string TargetType { get; set; } = string.Empty;
    public string TargetId { get; set; } = string.Empty;
    public string? CollectionName { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class FollowRecord
{
    public string FollowId { get; set; } = Guid.NewGuid().ToString("N");
    public string FollowerUserId { get; set; } = string.Empty;
    public string TargetType { get; set; } = string.Empty; // POST, ISSUE, ENTITY, USER
    public string TargetId { get; set; } = string.Empty;
    public string Status { get; set; } = "ACCEPTED"; // PENDING, ACCEPTED, DECLINED, BLOCKED
    public bool NotifyEnabled { get; set; } = true;
    public DateTime? RespondedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class HiddenItemRecord
{
    public string HideId { get; set; } = Guid.NewGuid().ToString("N");
    public string UserId { get; set; } = string.Empty;
    public string TargetType { get; set; } = string.Empty;
    public string TargetId { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class ContentReportRecord
{
    public string ReportId { get; set; } = Guid.NewGuid().ToString("N");
    public string ReporterUserId { get; set; } = string.Empty;
    public string TargetType { get; set; } = string.Empty;
    public string TargetId { get; set; } = string.Empty;
    public string? TargetOwnerUserId { get; set; }
    public string ViolationType { get; set; } = "OTHER"; // FAKE, SPAM, ABUSE, SCAM, PRIVACY, NSFW, OTHER
    public string? Details { get; set; }
    public string? ProofPhotoUrl { get; set; }
    public string Status { get; set; } = "OPEN"; // OPEN, UNDER_REVIEW, DISMISSED, ACTION_TAKEN
    public string? ReviewedBy { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? ResolutionNote { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class ChatConversationRecord
{
    public string ConversationId { get; set; } = Guid.NewGuid().ToString("N");
    public string ParticipantAId { get; set; } = string.Empty;
    public string ParticipantBId { get; set; } = string.Empty;
    public string Status { get; set; } = "ACTIVE";
    public string? LastMessageText { get; set; }
    public DateTime? LastMessageAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class ChatMessageRecord
{
    public string MessageId { get; set; } = Guid.NewGuid().ToString("N");
    public string ConversationId { get; set; } = string.Empty;
    public string SenderUserId { get; set; } = string.Empty;
    public string ReceiverUserId { get; set; } = string.Empty;
    public string MessageType { get; set; } = "TEXT"; // TEXT, IMAGE, SHARED_POST
    public string? MessageText { get; set; }
    public string? MediaUrl { get; set; }
    public string? SharedTargetId { get; set; }
    public string? ReplyToMessageId { get; set; }
    public string? ReplyPreview { get; set; }
    public Dictionary<string, List<string>> Reactions { get; set; } = new();
    public bool IsRead { get; set; }
    public DateTime? ReadAt { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class SocialPlatformService
{
    private readonly IBigQueryWriter _bq;
    private readonly IEngagementService _engagement;
    private readonly ILogger<SocialPlatformService> _logger;
    private readonly object _lock = new();
    private readonly string _storePath;
    private SocialStore _store;

    private class SocialStore
    {
        public List<SavedPostRecord> SavedPosts { get; set; } = new();
        public List<FollowRecord> Follows { get; set; } = new();
        public List<HiddenItemRecord> HiddenItems { get; set; } = new();
        public List<ContentReportRecord> Reports { get; set; } = new();
        public List<ChatConversationRecord> Conversations { get; set; } = new();
        public List<ChatMessageRecord> Messages { get; set; } = new();
    }

    public SocialPlatformService(IBigQueryWriter bq, IEngagementService engagement, ILogger<SocialPlatformService> logger)
    {
        _bq = bq;
        _engagement = engagement;
        _logger = logger;
        var dir = Path.Combine(AppContext.BaseDirectory, "data");
        Directory.CreateDirectory(dir);
        _storePath = Path.Combine(dir, "social_store.json");
        _store = Load();
    }

    private SocialStore Load()
    {
        try
        {
            if (File.Exists(_storePath))
                return JsonSerializer.Deserialize<SocialStore>(File.ReadAllText(_storePath)) ?? new SocialStore();
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Could not load social_store.json"); }
        return new SocialStore();
    }

    private void SaveLocked()
    {
        try
        {
            var tmp = $"{_storePath}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_store));
            File.Move(tmp, _storePath, overwrite: true);
        }
        catch (Exception ex) { _logger.LogError(ex, "Failed to save social_store.json"); }
    }

    // ---- Saved Posts ----
    public (bool Saved, int TotalSaves) ToggleSave(string userId, string targetType, string targetId, string? collectionName)
    {
        var type = targetType.Trim().ToUpperInvariant();
        bool saved;
        int total;
        SavedPostRecord? created = null;
        lock (_lock)
        {
            var existing = _store.SavedPosts.FirstOrDefault(s =>
                string.Equals(s.UserId, userId, StringComparison.OrdinalIgnoreCase) &&
                s.TargetType == type && s.TargetId == targetId);
            if (existing != null)
            {
                _store.SavedPosts.Remove(existing);
                saved = false;
            }
            else
            {
                created = new SavedPostRecord { UserId = userId, TargetType = type, TargetId = targetId, CollectionName = collectionName };
                _store.SavedPosts.Add(created);
                saved = true;
            }
            total = _store.SavedPosts.Count(s => s.TargetType == type && s.TargetId == targetId);
            SaveLocked();
        }
        if (saved && created != null)
        {
            _ = _bq.InsertRowAsync("rating_raw", "saved_posts", new Dictionary<string, object?>
            {
                ["save_id"] = created.SaveId,
                ["user_id"] = created.UserId,
                ["target_type"] = created.TargetType,
                ["target_id"] = created.TargetId,
                ["collection_name"] = created.CollectionName,
            }, userId, "POST_SAVED");
        }
        return (saved, total);
    }

    public List<SavedPostRecord> GetSavedPosts(string userId)
    {
        lock (_lock)
            return _store.SavedPosts.Where(s => string.Equals(s.UserId, userId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(s => s.CreatedAt).ToList();
    }

    // ---- Follows (USER follow starts PENDING for Instagram-style accept/decline) ----
    public async Task<(bool Following, string Status, FollowRecord? Record, int FollowersCount)> ToggleFollowAsync(
        string followerUserId, string targetType, string targetId)
    {
        var type = targetType.Trim().ToUpperInvariant();
        FollowRecord? created = null;
        bool following;
        string status = "REMOVED";
        int count;

        lock (_lock)
        {
            var existing = _store.Follows.FirstOrDefault(f =>
                string.Equals(f.FollowerUserId, followerUserId, StringComparison.OrdinalIgnoreCase) &&
                f.TargetType == type && f.TargetId == targetId);
            if (existing != null)
            {
                _store.Follows.Remove(existing);
                following = false;
            }
            else
            {
                created = new FollowRecord
                {
                    FollowerUserId = followerUserId,
                    TargetType = type,
                    TargetId = targetId,
                    Status = type == "USER" ? "PENDING" : "ACCEPTED",
                };
                _store.Follows.Add(created);
                following = true;
                status = created.Status;
            }
            count = _store.Follows.Count(f => f.TargetType == type && f.TargetId == targetId && f.Status == "ACCEPTED");
            SaveLocked();
        }

        if (created != null)
        {
            _ = _bq.InsertRowAsync("rating_raw", "follows", new Dictionary<string, object?>
            {
                ["follow_id"] = created.FollowId,
                ["follower_user_id"] = created.FollowerUserId,
                ["target_type"] = created.TargetType,
                ["target_id"] = created.TargetId,
                ["status"] = created.Status,
                ["notify_enabled"] = created.NotifyEnabled,
            }, followerUserId, type == "USER" ? "FOLLOW_REQUESTED" : "FOLLOWED");

            if (type == "USER")
            {
                await _engagement.CreateNotificationAsync(new NotificationRecord
                {
                    UserId = targetId,
                    Title = "New Follow Request",
                    Body = "Someone requested to follow you. Accept to unlock direct chat.",
                    Type = "FOLLOW_REQUEST",
                    ActorUserId = followerUserId,
                    TargetType = "USER",
                    TargetId = created.FollowId,
                });
            }
        }
        return (following, status, created, count);
    }

    public async Task<(bool Ok, FollowRecord? Follow, ChatConversationRecord? Conversation)> RespondToFollowAsync(
        string followId, string action)
    {
        var act = action.Trim().ToUpperInvariant();
        if (act != "ACCEPT" && act != "DECLINE" && act != "BLOCK") return (false, null, null);

        FollowRecord? follow;
        ChatConversationRecord? conv = null;
        lock (_lock)
        {
            follow = _store.Follows.FirstOrDefault(f => f.FollowId == followId);
            if (follow == null) return (false, null, null);
            follow.Status = act == "ACCEPT" ? "ACCEPTED" : act == "BLOCK" ? "BLOCKED" : "DECLINED";
            follow.RespondedAt = DateTime.UtcNow;

            if (follow.Status == "ACCEPTED" && follow.TargetType == "USER")
            {
                conv = EnsureConversationLocked(follow.FollowerUserId, follow.TargetId);
            }
            SaveLocked();
        }

        if (follow.Status == "ACCEPTED")
        {
            await _engagement.CreateNotificationAsync(new NotificationRecord
            {
                UserId = follow.FollowerUserId,
                Title = "Follow Accepted",
                Body = "Your follow request was accepted — direct chat is now unlocked!",
                Type = "FOLLOW_ACCEPTED",
                ActorUserId = follow.TargetId,
                TargetType = "CHAT",
                TargetId = conv?.ConversationId,
            });
        }
        return (true, follow, conv);
    }

    public List<FollowRecord> GetPendingFollowRequests(string userId)
    {
        lock (_lock)
            return _store.Follows.Where(f => f.TargetType == "USER" &&
                string.Equals(f.TargetId, userId, StringComparison.OrdinalIgnoreCase) &&
                f.Status == "PENDING").OrderByDescending(f => f.CreatedAt).ToList();
    }

    public List<FollowRecord> GetFollowing(string userId, string? targetType = null)
    {
        lock (_lock)
            return _store.Follows.Where(f =>
                string.Equals(f.FollowerUserId, userId, StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrWhiteSpace(targetType) || f.TargetType == targetType.Trim().ToUpperInvariant()))
                .OrderByDescending(f => f.CreatedAt).ToList();
    }

    // ---- Hide Items (personal feed filter) ----
    public HiddenItemRecord HideItem(string userId, string targetType, string targetId, string? reason)
    {
        var type = targetType.Trim().ToUpperInvariant();
        HiddenItemRecord rec;
        lock (_lock)
        {
            rec = new HiddenItemRecord { UserId = userId, TargetType = type, TargetId = targetId, Reason = reason };
            _store.HiddenItems.Add(rec);
            SaveLocked();
        }
        _ = _bq.InsertRowAsync("rating_raw", "hidden_items", new Dictionary<string, object?>
        {
            ["hide_id"] = rec.HideId,
            ["user_id"] = rec.UserId,
            ["target_type"] = rec.TargetType,
            ["target_id"] = rec.TargetId,
            ["reason"] = rec.Reason,
        }, userId, "ITEM_HIDDEN");
        return rec;
    }

    public List<HiddenItemRecord> GetHiddenItems(string userId)
    {
        lock (_lock)
            return _store.HiddenItems.Where(h => string.Equals(h.UserId, userId, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    // ---- Violation Reports (auto-hide UNDER_REVIEW when >= 3 unique reporters) ----
    public (ContentReportRecord Report, int TotalReportsForTarget, bool AutoHidden) SubmitReport(
        string reporterUserId, string targetType, string targetId, string? ownerUserId,
        string violationType, string? details, string? proofPhotoUrl)
    {
        var type = targetType.Trim().ToUpperInvariant();
        var vType = string.IsNullOrWhiteSpace(violationType) ? "OTHER" : violationType.Trim().ToUpperInvariant();
        ContentReportRecord rec;
        int uniqueCount;
        bool autoHidden;

        lock (_lock)
        {
            rec = new ContentReportRecord
            {
                ReporterUserId = reporterUserId,
                TargetType = type,
                TargetId = targetId,
                TargetOwnerUserId = ownerUserId,
                ViolationType = vType,
                Details = details?.Trim(),
                ProofPhotoUrl = proofPhotoUrl,
                Status = "OPEN",
            };
            _store.Reports.Add(rec);

            uniqueCount = _store.Reports
                .Where(r => r.TargetType == type && r.TargetId == targetId)
                .Select(r => r.ReporterUserId).Distinct(StringComparer.OrdinalIgnoreCase).Count();

            autoHidden = uniqueCount >= 3;
            if (autoHidden)
            {
                foreach (var r in _store.Reports.Where(r => r.TargetType == type && r.TargetId == targetId && r.Status == "OPEN"))
                    r.Status = "UNDER_REVIEW";
            }
            SaveLocked();
        }

        _ = _bq.InsertRowAsync("rating_raw", "content_reports", new Dictionary<string, object?>
        {
            ["report_id"] = rec.ReportId,
            ["reporter_user_id"] = rec.ReporterUserId,
            ["target_type"] = rec.TargetType,
            ["target_id"] = rec.TargetId,
            ["target_owner_user_id"] = rec.TargetOwnerUserId,
            ["violation_type"] = rec.ViolationType,
            ["details"] = rec.Details,
            ["proof_photo_url"] = rec.ProofPhotoUrl,
            ["status"] = rec.Status,
        }, reporterUserId, autoHidden ? "AUTO_HIDDEN_3_REPORTS" : "VIOLATION_REPORTED");

        return (rec, uniqueCount, autoHidden);
    }

    public List<ContentReportRecord> GetReports(string? status = null)
    {
        lock (_lock)
            return _store.Reports
                .Where(r => string.IsNullOrWhiteSpace(status) || r.Status.Equals(status.Trim(), StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => r.CreatedAt).ToList();
    }

    public ContentReportRecord? ResolveReport(string reportId, string status, string reviewedBy, string? resolutionNote)
    {
        lock (_lock)
        {
            var r = _store.Reports.FirstOrDefault(x => x.ReportId == reportId);
            if (r == null) return null;
            r.Status = status.Trim().ToUpperInvariant();
            r.ReviewedBy = reviewedBy;
            r.ReviewedAt = DateTime.UtcNow;
            r.ResolutionNote = resolutionNote;
            SaveLocked();
            return r;
        }
    }

    // ---- Follow-Accepted Direct Chat ----
    private ChatConversationRecord EnsureConversationLocked(string userA, string userB)
    {
        var existing = _store.Conversations.FirstOrDefault(c =>
            (string.Equals(c.ParticipantAId, userA, StringComparison.OrdinalIgnoreCase) && string.Equals(c.ParticipantBId, userB, StringComparison.OrdinalIgnoreCase)) ||
            (string.Equals(c.ParticipantAId, userB, StringComparison.OrdinalIgnoreCase) && string.Equals(c.ParticipantBId, userA, StringComparison.OrdinalIgnoreCase)));
        if (existing != null) return existing;

        var conv = new ChatConversationRecord { ParticipantAId = userA, ParticipantBId = userB };
        _store.Conversations.Add(conv);
        _ = _bq.InsertRowAsync("rating_raw", "chat_conversations", new Dictionary<string, object?>
        {
            ["conversation_id"] = conv.ConversationId,
            ["participant_a_id"] = conv.ParticipantAId,
            ["participant_b_id"] = conv.ParticipantBId,
            ["status"] = conv.Status,
        }, userA, "CHAT_UNLOCKED");
        return conv;
    }

    public bool CanUsersChat(string userA, string userB)
    {
        lock (_lock)
        {
            var blocked = _store.Follows.Any(f => f.TargetType == "USER" && f.Status == "BLOCKED" &&
                ((string.Equals(f.FollowerUserId, userA, StringComparison.OrdinalIgnoreCase) && string.Equals(f.TargetId, userB, StringComparison.OrdinalIgnoreCase)) ||
                 (string.Equals(f.FollowerUserId, userB, StringComparison.OrdinalIgnoreCase) && string.Equals(f.TargetId, userA, StringComparison.OrdinalIgnoreCase))));
            if (blocked) return false;

            return _store.Follows.Any(f => f.TargetType == "USER" && f.Status == "ACCEPTED" &&
                ((string.Equals(f.FollowerUserId, userA, StringComparison.OrdinalIgnoreCase) && string.Equals(f.TargetId, userB, StringComparison.OrdinalIgnoreCase)) ||
                 (string.Equals(f.FollowerUserId, userB, StringComparison.OrdinalIgnoreCase) && string.Equals(f.TargetId, userA, StringComparison.OrdinalIgnoreCase))));
        }
    }

    public List<ChatConversationRecord> GetConversations(string userId)
    {
        lock (_lock)
            return _store.Conversations
                .Where(c => string.Equals(c.ParticipantAId, userId, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(c.ParticipantBId, userId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(c => c.LastMessageAt ?? c.CreatedAt).ToList();
    }

    public async Task<(bool Ok, string? Error, ChatMessageRecord? Message)> SendMessageAsync(
        string conversationId, string senderId, string receiverId, string? text, string messageType = "TEXT",
        string? mediaUrl = null, string? sharedTargetId = null, string? replyToMessageId = null, string? replyPreview = null)
    {
        if (!CanUsersChat(senderId, receiverId))
            return (false, "Direct chat is locked until a follow request is accepted.", null);

        ChatMessageRecord msg;
        lock (_lock)
        {
            var conv = _store.Conversations.FirstOrDefault(c => c.ConversationId == conversationId)
                ?? EnsureConversationLocked(senderId, receiverId);

            var cleanText = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
            msg = new ChatMessageRecord
            {
                ConversationId = conv.ConversationId,
                SenderUserId = senderId,
                ReceiverUserId = receiverId,
                MessageType = messageType.ToUpperInvariant(),
                MessageText = cleanText,
                MediaUrl = mediaUrl,
                SharedTargetId = sharedTargetId,
                ReplyToMessageId = string.IsNullOrWhiteSpace(replyToMessageId) ? null : replyToMessageId.Trim(),
                ReplyPreview = string.IsNullOrWhiteSpace(replyPreview) ? null : replyPreview.Trim(),
            };
            _store.Messages.Add(msg);
            conv.LastMessageText = cleanText ?? $"[{msg.MessageType}]";
            conv.LastMessageAt = msg.CreatedAt;
            SaveLocked();
        }

        _ = _bq.InsertRowAsync("rating_raw", "chat_messages", new Dictionary<string, object?>
        {
            ["message_id"] = msg.MessageId,
            ["conversation_id"] = msg.ConversationId,
            ["sender_user_id"] = msg.SenderUserId,
            ["receiver_user_id"] = msg.ReceiverUserId,
            ["message_type"] = msg.MessageType,
            ["message_text"] = msg.MessageText,
            ["media_url"] = msg.MediaUrl,
            ["shared_target_id"] = msg.SharedTargetId,
            ["is_read"] = false,
            ["is_deleted"] = false,
        }, senderId, "CHAT_MESSAGE_SENT");

        await _engagement.CreateNotificationAsync(new NotificationRecord
        {
            UserId = receiverId,
            Title = "New Message",
            Body = string.IsNullOrWhiteSpace(msg.MessageText) ? "Sent an attachment" : msg.MessageText,
            Type = "CHAT",
            ActorUserId = senderId,
            TargetType = "CHAT",
            TargetId = msg.ConversationId,
        });

        return (true, null, msg);
    }

    public List<ChatMessageRecord> GetMessages(string conversationId, int? page = null, int? limit = null)
    {
        lock (_lock)
        {
            IEnumerable<ChatMessageRecord> q = _store.Messages
                .Where(m => m.ConversationId == conversationId && !m.IsDeleted)
                .OrderBy(m => m.CreatedAt);
            if (limit.HasValue && limit.Value > 0)
            {
                var p = Math.Max(1, page ?? 1);
                var take = Math.Clamp(limit.Value, 1, 200);
                q = q.Skip((p - 1) * take).Take(take);
            }
            return q.ToList();
        }
    }

    public ChatMessageRecord? ReactToMessage(string conversationId, string messageId, string userId, string emoji)
    {
        var cleanEmoji = string.IsNullOrWhiteSpace(emoji) ? "👍" : emoji.Trim();
        lock (_lock)
        {
            var msg = _store.Messages.FirstOrDefault(m => m.ConversationId == conversationId && m.MessageId == messageId && !m.IsDeleted);
            if (msg == null) return null;
            msg.Reactions ??= new Dictionary<string, List<string>>();
            if (!msg.Reactions.TryGetValue(cleanEmoji, out var users))
            {
                users = new List<string>();
                msg.Reactions[cleanEmoji] = users;
            }
            var existing = users.FirstOrDefault(u => string.Equals(u, userId, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                users.Remove(existing);
                if (users.Count == 0) msg.Reactions.Remove(cleanEmoji);
            }
            else
            {
                users.Add(userId);
            }
            SaveLocked();
            return msg;
        }
    }

    public int MarkConversationRead(string conversationId, string readerUserId)
    {
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            var count = 0;
            foreach (var m in _store.Messages.Where(m =>
                m.ConversationId == conversationId &&
                string.Equals(m.ReceiverUserId, readerUserId, StringComparison.OrdinalIgnoreCase) &&
                !m.IsRead))
            {
                m.IsRead = true;
                m.ReadAt = now;
                count++;
            }
            if (count > 0) SaveLocked();
            return count;
        }
    }
}
