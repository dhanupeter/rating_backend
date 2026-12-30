using System.Text.Json;

namespace Rating.API.Services;

public class AskNearbyAnswer
{
    public string AnswerId { get; set; } = Guid.NewGuid().ToString("N");
    public string UserId { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string AnswerText { get; set; } = string.Empty;
    public string? TaggedEntityId { get; set; }
    public string? TaggedEntityName { get; set; }
    public string? TaggedEntityCategory { get; set; }
    public double? TaggedEntityRating { get; set; }
    public List<string> HelpfulUserIds { get; set; } = new();
    public int HelpfulCount => HelpfulUserIds.Count;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class AskNearbyQuestion
{
    public string QuestionId { get; set; } = Guid.NewGuid().ToString("N");
    public string UserId { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
    public string Category { get; set; } = "GENERAL";
    public string Location { get; set; } = "Local Area";
    public double RadiusKm { get; set; } = 10.0;
    public List<AskNearbyAnswer> Answers { get; set; } = new();
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class TrustRadarAlert
{
    public string AlertId { get; set; } = Guid.NewGuid().ToString("N");
    public string UserId { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
    public string AlertType { get; set; } = "OVERCHARGE"; // OVERCHARGE, SCAM, HIDDEN_FEES, FAKE_PARTS, ROAD_ALERT, SAFETY
    public string Severity { get; set; } = "MEDIUM"; // LOW, MEDIUM, HIGH
    public string Location { get; set; } = "Local Area";
    public string? EntityId { get; set; }
    public string? EntityName { get; set; }
    public string? ProofPhotoUrl { get; set; }
    public List<string> ConfirmedUserIds { get; set; } = new();
    public int ConfirmationsCount => ConfirmedUserIds.Count;
    public bool IsVerifiedAlert => ConfirmedUserIds.Count >= 3;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class OwnerOfficialResponse
{
    public string ResponseId { get; set; } = Guid.NewGuid().ToString("N");
    public string EntityId { get; set; } = string.Empty;
    public string ResponderUserId { get; set; } = string.Empty;
    public string ResponderName { get; set; } = string.Empty;
    public string RoleLabel { get; set; } = "Verified Owner"; // Verified Owner, Civic Authority, Store Manager
    public string ResponseText { get; set; } = string.Empty;
    public string? ProofPhotoUrl { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class LeaderboardEntry
{
    public int Rank { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string PhotoUrl { get; set; } = string.Empty;
    public int TrustScore { get; set; }
    public int VerifiedReviews { get; set; }
    public int HelpfulAnswers { get; set; }
    public int StreakDays { get; set; }
    public string Badge { get; set; } = "Local Member";
}

/// <summary>
/// Persists Ask Nearby Q&amp;A, Trust Radar Alerts, Owner Official Responses,
/// and computes the live City Leaderboard with atomic compact JSON writes.
/// </summary>
public class CommunityFeatureService
{
    private readonly ISpannerService _spanner;
    private readonly IEngagementService _engagement;
    private readonly ILogger<CommunityFeatureService> _logger;
    private readonly object _lock = new();
    private readonly string _storePath;
    private CommunityStore _store;

    private class CommunityStore
    {
        public List<AskNearbyQuestion> Questions { get; set; } = new();
        public List<TrustRadarAlert> Alerts { get; set; } = new();
        public List<OwnerOfficialResponse> OwnerResponses { get; set; } = new();
    }

    public CommunityFeatureService(
        ISpannerService spanner,
        IEngagementService engagement,
        ILogger<CommunityFeatureService> logger)
    {
        _spanner = spanner;
        _engagement = engagement;
        _logger = logger;
        var dir = Path.Combine(AppContext.BaseDirectory, "data");
        Directory.CreateDirectory(dir);
        _storePath = Path.Combine(dir, "community_features.json");
        _store = Load();
    }

    private CommunityStore Load()
    {
        try
        {
            if (File.Exists(_storePath))
                return JsonSerializer.Deserialize<CommunityStore>(File.ReadAllText(_storePath)) ?? new CommunityStore();
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Could not load community_features.json"); }
        return new CommunityStore();
    }

    private void SaveLocked()
    {
        try
        {
            var tmp = $"{_storePath}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_store));
            File.Move(tmp, _storePath, overwrite: true);
        }
        catch (Exception ex) { _logger.LogError(ex, "Failed to save community_features.json"); }
    }

    // ---- Ask Nearby ----
    public List<AskNearbyQuestion> GetQuestions(string? category = null, string? search = null, int? page = null, int? limit = null)
    {
        lock (_lock)
        {
            IEnumerable<AskNearbyQuestion> q = _store.Questions.OrderByDescending(x => x.CreatedAt);
            if (!string.IsNullOrWhiteSpace(category) && !category.Equals("ALL", StringComparison.OrdinalIgnoreCase))
                q = q.Where(x => x.Category.Equals(category.Trim(), StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                q = q.Where(x =>
                    x.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    x.Details.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    x.Location.Contains(term, StringComparison.OrdinalIgnoreCase));
            }
            if (limit.HasValue && limit.Value > 0)
            {
                var p = Math.Max(1, page ?? 1);
                var take = Math.Clamp(limit.Value, 1, 100);
                q = q.Skip((p - 1) * take).Take(take);
            }
            return q.ToList();
        }
    }

    public AskNearbyQuestion CreateQuestion(
        string userId, string userName, string title, string details, string category, string location, double radiusKm)
    {
        var item = new AskNearbyQuestion
        {
            UserId = userId,
            UserName = string.IsNullOrWhiteSpace(userName) ? "Rating Member" : userName.Trim(),
            Title = title.Trim(),
            Details = details.Trim(),
            Category = string.IsNullOrWhiteSpace(category) ? "GENERAL" : category.Trim().ToUpperInvariant(),
            Location = string.IsNullOrWhiteSpace(location) ? "Local Area" : location.Trim(),
            RadiusKm = radiusKm > 0 ? radiusKm : 10.0,
        };
        lock (_lock)
        {
            _store.Questions.Add(item);
            SaveLocked();
        }
        return item;
    }

    public async Task<AskNearbyAnswer?> AddAnswerAsync(
        string questionId, string userId, string userName, string answerText,
        string? taggedEntityId, string? taggedEntityName, string? taggedEntityCategory, double? taggedEntityRating)
    {
        AskNearbyAnswer? ans = null;
        string? askerId = null;
        string? qTitle = null;
        lock (_lock)
        {
            var q = _store.Questions.FirstOrDefault(x => x.QuestionId == questionId);
            if (q == null) return null;
            ans = new AskNearbyAnswer
            {
                UserId = userId,
                UserName = string.IsNullOrWhiteSpace(userName) ? "Rating Member" : userName.Trim(),
                AnswerText = answerText.Trim(),
                TaggedEntityId = string.IsNullOrWhiteSpace(taggedEntityId) ? null : taggedEntityId.Trim(),
                TaggedEntityName = string.IsNullOrWhiteSpace(taggedEntityName) ? null : taggedEntityName.Trim(),
                TaggedEntityCategory = string.IsNullOrWhiteSpace(taggedEntityCategory) ? null : taggedEntityCategory.Trim(),
                TaggedEntityRating = taggedEntityRating,
            };
            q.Answers.Insert(0, ans);
            askerId = q.UserId;
            qTitle = q.Title;
            SaveLocked();
        }

        if (!string.IsNullOrWhiteSpace(askerId) && !string.Equals(askerId, userId, StringComparison.OrdinalIgnoreCase))
        {
            await _engagement.CreateNotificationAsync(new NotificationRecord
            {
                UserId = askerId,
                Title = "New Local Recommendation",
                Body = $"{ans.UserName} answered your question: {qTitle}",
                DetailMessage = ans.AnswerText,
                Type = "ASK_NEARBY",
                ActorUserId = userId,
                ActorName = ans.UserName,
                TargetType = "ASK_NEARBY",
                TargetId = questionId,
            });
        }
        return ans;
    }

    public async Task<(bool Ok, int HelpfulCount)> MarkAnswerHelpfulAsync(string questionId, string answerId, string userId)
    {
        string? answerAuthorId = null;
        int count = 0;
        bool added = false;
        lock (_lock)
        {
            var q = _store.Questions.FirstOrDefault(x => x.QuestionId == questionId);
            var ans = q?.Answers.FirstOrDefault(a => a.AnswerId == answerId);
            if (ans == null) return (false, 0);
            if (!ans.HelpfulUserIds.Any(id => string.Equals(id, userId, StringComparison.OrdinalIgnoreCase)))
            {
                ans.HelpfulUserIds.Add(userId);
                added = true;
                SaveLocked();
            }
            count = ans.HelpfulUserIds.Count;
            answerAuthorId = ans.UserId;
        }

        if (added && !string.IsNullOrWhiteSpace(answerAuthorId) && !string.Equals(answerAuthorId, userId, StringComparison.OrdinalIgnoreCase))
        {
            await _engagement.CreateNotificationAsync(new NotificationRecord
            {
                UserId = answerAuthorId,
                Title = "Helpful Recommendation (+5 pts)",
                Body = "Someone marked your Ask Nearby answer helpful!",
                DetailMessage = "You earned +5 Trust Points for helping a neighbor.",
                Type = "REPUTATION",
                ActorUserId = userId,
                TargetType = "ASK_NEARBY",
                TargetId = questionId,
                PointsDelta = 5,
            });
        }
        return (true, count);
    }

    // ---- Trust Radar Alerts ----
    public List<TrustRadarAlert> GetAlerts(string? entityId = null, string? alertType = null, int? page = null, int? limit = null)
    {
        lock (_lock)
        {
            IEnumerable<TrustRadarAlert> list = _store.Alerts
                .OrderByDescending(a => a.ConfirmedUserIds.Count)
                .ThenByDescending(a => a.CreatedAt);
            if (!string.IsNullOrWhiteSpace(entityId))
                list = list.Where(a => string.Equals(a.EntityId, entityId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(alertType) && !alertType.Equals("ALL", StringComparison.OrdinalIgnoreCase))
                list = list.Where(a => a.AlertType.Equals(alertType.Trim(), StringComparison.OrdinalIgnoreCase));
            if (limit.HasValue && limit.Value > 0)
            {
                var p = Math.Max(1, page ?? 1);
                var take = Math.Clamp(limit.Value, 1, 100);
                list = list.Skip((p - 1) * take).Take(take);
            }
            return list.ToList();
        }
    }

    public TrustRadarAlert CreateAlert(
        string userId, string userName, string title, string details, string alertType,
        string severity, string location, string? entityId, string? entityName, string? proofPhotoUrl)
    {
        var alert = new TrustRadarAlert
        {
            UserId = userId,
            UserName = string.IsNullOrWhiteSpace(userName) ? "Rating Member" : userName.Trim(),
            Title = title.Trim(),
            Details = details.Trim(),
            AlertType = string.IsNullOrWhiteSpace(alertType) ? "OVERCHARGE" : alertType.Trim().ToUpperInvariant(),
            Severity = string.IsNullOrWhiteSpace(severity) ? "MEDIUM" : severity.Trim().ToUpperInvariant(),
            Location = string.IsNullOrWhiteSpace(location) ? "Local Area" : location.Trim(),
            EntityId = string.IsNullOrWhiteSpace(entityId) ? null : entityId.Trim(),
            EntityName = string.IsNullOrWhiteSpace(entityName) ? null : entityName.Trim(),
            ProofPhotoUrl = string.IsNullOrWhiteSpace(proofPhotoUrl) ? null : proofPhotoUrl.Trim(),
            ConfirmedUserIds = new List<string> { userId },
        };
        lock (_lock)
        {
            _store.Alerts.Add(alert);
            SaveLocked();
        }
        return alert;
    }

    public (bool Ok, int Confirmations, bool IsVerified) ConfirmAlert(string alertId, string userId)
    {
        lock (_lock)
        {
            var alert = _store.Alerts.FirstOrDefault(a => a.AlertId == alertId);
            if (alert == null) return (false, 0, false);
            if (!alert.ConfirmedUserIds.Any(id => string.Equals(id, userId, StringComparison.OrdinalIgnoreCase)))
            {
                alert.ConfirmedUserIds.Add(userId);
                SaveLocked();
            }
            return (true, alert.ConfirmedUserIds.Count, alert.IsVerifiedAlert);
        }
    }

    // ---- Owner / Official Responses ----
    public List<OwnerOfficialResponse> GetOwnerResponses(string entityId)
    {
        lock (_lock)
        {
            return _store.OwnerResponses
                .Where(r => string.Equals(r.EntityId, entityId.Trim(), StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => r.CreatedAt)
                .ToList();
        }
    }

    public OwnerOfficialResponse AddOwnerResponse(
        string entityId, string responderUserId, string responderName, string roleLabel, string responseText, string? proofPhotoUrl)
    {
        var resp = new OwnerOfficialResponse
        {
            EntityId = entityId.Trim(),
            ResponderUserId = responderUserId.Trim(),
            ResponderName = string.IsNullOrWhiteSpace(responderName) ? "Representative" : responderName.Trim(),
            RoleLabel = string.IsNullOrWhiteSpace(roleLabel) ? "Owner" : roleLabel.Trim(),
            ResponseText = responseText.Trim(),
            ProofPhotoUrl = string.IsNullOrWhiteSpace(proofPhotoUrl) ? null : proofPhotoUrl.Trim(),
        };
        lock (_lock)
        {
            _store.OwnerResponses.Add(resp);
            SaveLocked();
        }
        return resp;
    }

    // ---- City Leaderboard & Streaks ----
    public async Task<List<LeaderboardEntry>> GetLeaderboardAsync(int limit = 25)
    {
        var entities = await _spanner.GetAllEntitiesAsync();
        var issues = await _spanner.GetAllIssuesAsync();
        var map = new Dictionary<string, (string Name, string Photo, int Reviews, int Helpful, HashSet<string> ActiveDays)>(
            StringComparer.OrdinalIgnoreCase);

        void Touch(string uid, string name, string photo, int addRev, int addHelp, DateTime dt)
        {
            if (string.IsNullOrWhiteSpace(uid) ||
                uid.Equals("anonymous", StringComparison.OrdinalIgnoreCase) ||
                uid.Equals("api-user", StringComparison.OrdinalIgnoreCase))
                return;

            if (!map.TryGetValue(uid, out var cur))
                cur = (name, photo, 0, 0, new HashSet<string>());

            var bestName = !string.IsNullOrWhiteSpace(cur.Name) && cur.Name != "Community User" ? cur.Name : name;
            var bestPhoto = cur.Photo.StartsWith("http") ? cur.Photo : photo;
            cur.ActiveDays.Add(dt.ToString("yyyy-MM-dd"));
            map[uid] = (bestName, bestPhoto, cur.Reviews + addRev, cur.Helpful + addHelp, cur.ActiveDays);
        }

        foreach (var e in entities)
        {
            foreach (var r in e.RecentReviews)
            {
                Touch(r.UserId, r.UserName, r.UserPhotoUrl, 1, (int)r.HelpfulVotes, r.CreatedAt);
            }
        }

        foreach (var iss in issues)
        {
            if (!string.IsNullOrWhiteSpace(iss.ReportedByUserId))
            {
                var fixedBonus = string.Equals(iss.Status, "Fixed", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(iss.Status, "Resolved", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
                Touch(iss.ReportedByUserId, iss.ReportedByUserName ?? "Rating Member", string.Empty, 0, fixedBonus, iss.CreatedAt);
            }
        }

        lock (_lock)
        {
            foreach (var q in _store.Questions)
            {
                foreach (var a in q.Answers)
                {
                    Touch(a.UserId, a.UserName, string.Empty, 0, a.HelpfulUserIds.Count + 1, a.CreatedAt);
                }
            }
            foreach (var al in _store.Alerts)
            {
                Touch(al.UserId, al.UserName, string.Empty, 0, al.ConfirmedUserIds.Count, al.CreatedAt);
            }
        }

        var entries = new List<LeaderboardEntry>();
        foreach (var kv in map)
        {
            var trust = await _engagement.CalculateTrustScoreAsync(kv.Key);
            var score = trust.TrustScore + (kv.Value.Reviews * 12) + (kv.Value.Helpful * 5);
            var streak = Math.Max(1, kv.Value.ActiveDays.Count);
            var badge = score >= 350 ? "City Legend"
                : score >= 220 ? "Top Trusted User"
                : trust.IsTrustedUser || score >= 140 ? "Trusted User"
                : "Active Member";

            entries.Add(new LeaderboardEntry
            {
                UserId = kv.Key,
                DisplayName = string.IsNullOrWhiteSpace(kv.Value.Name) ? "Rating Member" : kv.Value.Name,
                PhotoUrl = kv.Value.Photo,
                TrustScore = score,
                VerifiedReviews = kv.Value.Reviews,
                HelpfulAnswers = kv.Value.Helpful,
                StreakDays = streak,
                Badge = badge,
            });
        }

        var ranked = entries
            .OrderByDescending(e => e.TrustScore)
            .ThenByDescending(e => e.VerifiedReviews)
            .Take(Math.Clamp(limit, 1, 100))
            .ToList();

        for (var i = 0; i < ranked.Count; i++)
            ranked[i].Rank = i + 1;

        return ranked;
    }
}
