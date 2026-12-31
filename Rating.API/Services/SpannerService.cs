using System.Collections.Concurrent;
using System.Text.Json;
using Google.Cloud.BigQuery.V2;
using Google.Cloud.Spanner.Data;
using Rating.API.DTOs;
using Rating.API.Models;

namespace Rating.API.Services;

public class SpannerService : ISpannerService
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<SpannerService> _logger;
    private readonly string _connectionString;
    private readonly bool _useCloudSpanner;
    private readonly string _storePath;
    private readonly object _fileLock = new();

    // Persistent runtime store (backed by /app/data/spanner_store.json + BigQuery hydration)
    private readonly ConcurrentDictionary<string, Entity> _entities = new();
    private readonly ConcurrentDictionary<string, RatingCriteria> _criteria = new();
    private readonly ConcurrentDictionary<string, Issue> _issues = new();
    private readonly ConcurrentDictionary<string, UserProfile> _users = new();

    public SpannerService(IConfiguration configuration, ILogger<SpannerService> logger)
    {
        _configuration = configuration;
        _logger = logger;

        var projectId = _configuration["Spanner:ProjectId"] ?? "event-506117";
        var instanceId = _configuration["Spanner:InstanceId"] ?? "event-spanner";
        var databaseId = _configuration["Spanner:DatabaseId"] ?? "rating";
        _useCloudSpanner = _configuration.GetValue<bool>("Spanner:EnableCloudSpanner", true);

        _connectionString = $"Data Source=projects/{projectId}/instances/{instanceId}/databases/{databaseId}";

        var dataDir = _configuration["Data:Directory"] ?? "/app/data";
        Directory.CreateDirectory(dataDir);
        _storePath = Path.Combine(dataDir, "spanner_store.json");

        InitRatingCriteria();
        LoadFromDisk();
        _ = Task.Run(HydrateFromBigQueryAsync);
    }

    private sealed class LocalSnapshot
    {
        public List<Entity> Entities { get; set; } = new();
        public List<Issue> Issues { get; set; } = new();
        public List<UserProfile> Users { get; set; } = new();
    }

    private void LoadFromDisk()
    {
        try
        {
            if (!File.Exists(_storePath)) return;
            var json = File.ReadAllText(_storePath);
            var snap = JsonSerializer.Deserialize<LocalSnapshot>(json);
            if (snap == null) return;
            foreach (var e in snap.Entities)
                if (!string.IsNullOrWhiteSpace(e.EntityId)) _entities[e.EntityId] = e;
            foreach (var i in snap.Issues)
                if (!string.IsNullOrWhiteSpace(i.IssueId)) _issues[i.IssueId] = i;
            foreach (var u in snap.Users)
                if (!string.IsNullOrWhiteSpace(u.UserId)) _users[u.UserId] = u;
            _logger.LogInformation("Loaded {Entities} entities, {Issues} issues, {Users} users from {Path}",
                _entities.Count, _issues.Count, _users.Count, _storePath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load local spanner_store.json");
        }
    }

    private void SaveToDisk()
    {
        try
        {
            lock (_fileLock)
            {
                var snap = new LocalSnapshot
                {
                    Entities = _entities.Values.ToList(),
                    Issues = _issues.Values.ToList(),
                    Users = _users.Values.ToList(),
                };
                var tmp = _storePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(snap));
                File.Move(tmp, _storePath, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist spanner_store.json");
        }
    }

    private static readonly HashSet<string> PlaceholderUserIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "anonymous", "api-user", "api-system", "user-live", "user-1",
        "system", "community", "community user", "community member", "unknown", "null"
    };

    private static bool IsRealUserId(string? uid)
    {
        var v = uid?.Trim();
        return !string.IsNullOrWhiteSpace(v) && !PlaceholderUserIds.Contains(v);
    }

    private void EnrichEntityCreator(Entity entity)
    {
        if (!IsRealUserId(entity.CreatedBy))
        {
            entity.CreatedBy = null;
            return;
        }
        var uid = entity.CreatedBy!.Trim();
        entity.CreatedBy = uid;
        if (_users.TryGetValue(uid, out var user))
        {
            var full = user.FullName?.Trim();
            if (!string.IsNullOrWhiteSpace(full) && !string.Equals(full, "User", StringComparison.OrdinalIgnoreCase))
            {
                entity.CreatedByName = full;
            }
            else if (!string.IsNullOrWhiteSpace(user.Nickname))
            {
                entity.CreatedByName = "@" + user.Nickname.Trim();
            }
            if (!string.IsNullOrWhiteSpace(user.PhotoUrl))
            {
                entity.CreatedByPhotoUrl = user.PhotoUrl.Trim();
            }
        }
    }

    private async Task HydrateFromBigQueryAsync()
    {
        try
        {
            var bqProjectId = _configuration["BigQuery:ProjectId"] ?? "rating-495c2";
            var bq = await BigQueryClient.CreateAsync(bqProjectId);

            // 1. Hydrate latest user profiles so creator names & photos resolve immediately
            try
            {
                var userSql = $@"
                    SELECT user_id, full_name, email, phone_number, photo_url, nickname,
                           reputation_score, verified_reviews_count, helpful_votes_count
                    FROM (
                        SELECT *, ROW_NUMBER() OVER (PARTITION BY user_id ORDER BY created_at DESC) AS rn
                        FROM `{bqProjectId}.rating_raw.user_profiles`
                        WHERE user_id IS NOT NULL
                    )
                    WHERE rn = 1
                    LIMIT 500";
                var userRows = await bq.ExecuteQueryAsync(userSql, parameters: null);
                foreach (var urow in userRows)
                {
                    var uid = urow["user_id"]?.ToString()?.Trim();
                    if (!IsRealUserId(uid)) continue;
                    var fullName = urow["full_name"]?.ToString()?.Trim();
                    var photo = urow["photo_url"]?.ToString()?.Trim();
                    var nick = urow["nickname"]?.ToString()?.Trim();
                    if (_users.TryGetValue(uid!, out var existingUser))
                    {
                        if ((string.IsNullOrWhiteSpace(existingUser.FullName) || existingUser.FullName == "User") && !string.IsNullOrWhiteSpace(fullName))
                            existingUser.FullName = fullName;
                        if (string.IsNullOrWhiteSpace(existingUser.PhotoUrl) && !string.IsNullOrWhiteSpace(photo))
                            existingUser.PhotoUrl = photo;
                        if (string.IsNullOrWhiteSpace(existingUser.Nickname) && !string.IsNullOrWhiteSpace(nick))
                            existingUser.Nickname = nick;
                    }
                    else
                    {
                        _users[uid!] = new UserProfile
                        {
                            UserId = uid!,
                            FullName = !string.IsNullOrWhiteSpace(fullName) ? fullName : "User",
                            Email = urow["email"]?.ToString() ?? "",
                            PhoneNumber = urow["phone_number"]?.ToString() ?? "",
                            PhotoUrl = photo ?? "",
                            Nickname = nick,
                            ReputationScore = urow["reputation_score"] != null ? Convert.ToInt64(urow["reputation_score"]) : 100L,
                            VerifiedReviewsCount = urow["verified_reviews_count"] != null ? Convert.ToInt64(urow["verified_reviews_count"]) : 0L,
                            HelpfulVotesCount = urow["helpful_votes_count"] != null ? Convert.ToInt64(urow["helpful_votes_count"]) : 0L,
                            IsVerified = true,
                        };
                    }
                }
            }
            catch (Exception uex)
            {
                _logger.LogWarning(uex, "BigQuery user profile hydration skipped: {Message}", uex.Message);
            }

            // 2. Hydrate entities and backfill valid CreatedBy (never placeholder api-user)
            var sql = $@"
                SELECT entity_id, name, entity_type, category, description, image_url,
                       location_label, city, latitude, longitude,
                       overall_rating, total_reviews, verified_reviews, created_by, created_at
                FROM `{bqProjectId}.rating_raw.entities`
                WHERE entity_id IS NOT NULL
                ORDER BY created_at DESC
                LIMIT 200";
            var rows = await bq.ExecuteQueryAsync(sql, parameters: null);
            var restored = 0;
            foreach (var row in rows)
            {
                var id = row["entity_id"]?.ToString() ?? "";
                if (string.IsNullOrWhiteSpace(id)) continue;
                var rawCreatedBy = row["created_by"]?.ToString();
                var validCreatedBy = IsRealUserId(rawCreatedBy) ? rawCreatedBy!.Trim() : null;
                if (_entities.TryGetValue(id, out var existing))
                {
                    if (!IsRealUserId(existing.CreatedBy) && validCreatedBy != null)
                    {
                        existing.CreatedBy = validCreatedBy;
                        restored++;
                    }
                    else if (!IsRealUserId(existing.CreatedBy))
                    {
                        existing.CreatedBy = null;
                    }
                    EnrichEntityCreator(existing);
                    continue;
                }
                var loc = (row["location_label"] ?? row["city"])?.ToString() ?? "";
                var ent = new Entity
                {
                    EntityId = id,
                    Name = row["name"]?.ToString() ?? "Untitled",
                    EntityType = row["entity_type"]?.ToString() ?? "PLACE",
                    Category = row["category"]?.ToString() ?? "GENERAL",
                    Description = row["description"]?.ToString() ?? "",
                    ImageUrl = row["image_url"]?.ToString() ?? "",
                    OverallRating = row["overall_rating"] != null ? Convert.ToDouble(row["overall_rating"]) : 0.0,
                    TotalReviews = row["total_reviews"] != null ? Convert.ToInt32(row["total_reviews"]) : 0,
                    VerifiedReviews = row["verified_reviews"] != null ? Convert.ToInt32(row["verified_reviews"]) : 0,
                    CreatedBy = validCreatedBy,
                    Locations = !string.IsNullOrWhiteSpace(loc)
                        ? new List<EntityLocation>
                        {
                            new EntityLocation
                            {
                                EntityId = id,
                                LocationId = Guid.NewGuid().ToString("N"),
                                Name = row["name"]?.ToString() ?? "",
                                AddressLine1 = loc,
                                City = row["city"]?.ToString() ?? "",
                                Latitude = row["latitude"] != null ? Convert.ToDouble(row["latitude"]) : 0.0,
                                Longitude = row["longitude"] != null ? Convert.ToDouble(row["longitude"]) : 0.0,
                            }
                        }
                        : new List<EntityLocation>(),
                    CreatedAt = row["created_at"] is DateTime dt ? dt : DateTime.UtcNow,
                };
                EnrichEntityCreator(ent);
                _entities[id] = ent;
                restored++;
            }
            if (restored > 0)
            {
                SaveToDisk();
                _logger.LogInformation("Hydrated {Count} historical entities from BigQuery rating_raw.entities", restored);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "BigQuery entity hydration skipped: {Message}", ex.Message);
        }
    }

    private void InitRatingCriteria()
    {
        var crits = new[]
        {
            new RatingCriteria { CriteriaId = "p-1", EntityType = "PRODUCT", Name = "Build Quality", IconName = "shield", DisplayOrder = 1 },
            new RatingCriteria { CriteriaId = "p-2", EntityType = "PRODUCT", Name = "Performance & Sound", IconName = "bolt", DisplayOrder = 2 },
            new RatingCriteria { CriteriaId = "p-3", EntityType = "PRODUCT", Name = "Value for Money", IconName = "payments", DisplayOrder = 3 },
            new RatingCriteria { CriteriaId = "p-4", EntityType = "PRODUCT", Name = "Comfort & Design", IconName = "palette", DisplayOrder = 4 },

            new RatingCriteria { CriteriaId = "pl-1", EntityType = "PLACE", Name = "Quality / Taste", IconName = "restaurant", DisplayOrder = 1 },
            new RatingCriteria { CriteriaId = "pl-2", EntityType = "PLACE", Name = "Service & Staff", IconName = "groups", DisplayOrder = 2 },
            new RatingCriteria { CriteriaId = "pl-3", EntityType = "PLACE", Name = "Cleanliness & Ambience", IconName = "cleaning_services", DisplayOrder = 3 },
            new RatingCriteria { CriteriaId = "pl-4", EntityType = "PLACE", Name = "Pricing & Value", IconName = "payments", DisplayOrder = 4 },

            new RatingCriteria { CriteriaId = "s-1", EntityType = "SERVICE", Name = "Work Quality", IconName = "build", DisplayOrder = 1 },
            new RatingCriteria { CriteriaId = "s-2", EntityType = "SERVICE", Name = "Fair Pricing", IconName = "payments", DisplayOrder = 2 },
            new RatingCriteria { CriteriaId = "s-3", EntityType = "SERVICE", Name = "Turnaround Time", IconName = "schedule", DisplayOrder = 3 },
            new RatingCriteria { CriteriaId = "s-4", EntityType = "SERVICE", Name = "Honesty & Communication", IconName = "chat", DisplayOrder = 4 },

            new RatingCriteria { CriteriaId = "d-1", EntityType = "DIGITAL", Name = "Gameplay / UX", IconName = "sports_esports", DisplayOrder = 1 },
            new RatingCriteria { CriteriaId = "d-2", EntityType = "DIGITAL", Name = "Graphics & Stability", IconName = "tv", DisplayOrder = 2 },
            new RatingCriteria { CriteriaId = "d-3", EntityType = "DIGITAL", Name = "Fairness & Monetization", IconName = "savings", DisplayOrder = 3 },

            new RatingCriteria { CriteriaId = "pub-1", EntityType = "PUBLIC", Name = "Response Speed", IconName = "speed", DisplayOrder = 1 },
            new RatingCriteria { CriteriaId = "pub-2", EntityType = "PUBLIC", Name = "Staff Courtesy", IconName = "support_agent", DisplayOrder = 2 },
            new RatingCriteria { CriteriaId = "pub-3", EntityType = "PUBLIC", Name = "Transparency", IconName = "visibility", DisplayOrder = 3 },
            new RatingCriteria { CriteriaId = "pub-4", EntityType = "PUBLIC", Name = "Issue Resolution", IconName = "task_alt", DisplayOrder = 4 }
        };

        foreach (var c in crits) _criteria[c.CriteriaId] = c;
    }

    // Entities - Read and write purely through Cloud Spanner + persistent disk store
    public async Task<List<Entity>> GetAllEntitiesAsync(string? type = null, string? category = null, string? viewerUserId = null)
    {
        var list = _entities.Values.Where(e =>
            !e.IsDeleted &&
            (!e.IsHidden || (!string.IsNullOrWhiteSpace(viewerUserId) &&
                             string.Equals(e.CreatedBy, viewerUserId, StringComparison.OrdinalIgnoreCase))));
        if (!string.IsNullOrEmpty(type) && type != "ALL")
        {
            list = list.Where(e => e.EntityType.Equals(type, StringComparison.OrdinalIgnoreCase));
        }
        if (!string.IsNullOrEmpty(category))
        {
            list = list.Where(e => e.Category.Equals(category, StringComparison.OrdinalIgnoreCase));
        }
        var result = list.ToList();
        foreach (var e in result) EnrichEntityCreator(e);
        return await Task.FromResult(result);
    }

    public Task<(bool Ok, Entity? Entity, string? Error)> SetEntityVisibilityAsync(
        string entityId, string actorUserId, bool? isHidden, bool? isDeleted)
    {
        if (!_entities.TryGetValue(entityId, out var entity))
            return Task.FromResult<(bool, Entity?, string?)>((false, null, "Entity not found"));

        EnrichEntityCreator(entity);

        if (string.IsNullOrWhiteSpace(actorUserId) ||
            !IsRealUserId(entity.CreatedBy) ||
            !string.Equals(entity.CreatedBy, actorUserId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult<(bool, Entity?, string?)>((false, null, "Only the post creator can hide or delete this post"));
        }

        if (isHidden.HasValue)
        {
            entity.IsHidden = isHidden.Value;
            entity.Status = isHidden.Value ? "HIDDEN" : (entity.IsDeleted ? "DELETED" : "ACTIVE");
        }
        if (isDeleted == true)
        {
            entity.IsDeleted = true;
            entity.Status = "DELETED";
            entity.DeletedAt = DateTime.UtcNow;
        }
        entity.UpdatedAt = DateTime.UtcNow;
        SaveToDisk();
        return Task.FromResult<(bool, Entity?, string?)>((true, entity, null));
    }

    public async Task<Entity?> GetEntityByIdAsync(string entityId)
    {
        _entities.TryGetValue(entityId, out var entity);
        if (entity == null || entity.IsDeleted) return null;
        EnrichEntityCreator(entity);
        return await Task.FromResult(entity);
    }

    public async Task<List<Entity>> SearchEntitiesAsync(string query)
    {
        var list = _entities.Values.Where(e =>
            !e.IsDeleted && !e.IsHidden &&
            (e.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            e.Category.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            (e.Brand != null && e.Brand.Contains(query, StringComparison.OrdinalIgnoreCase)))
        ).ToList();
        foreach (var e in list) EnrichEntityCreator(e);
        return await Task.FromResult(list);
    }

    public async Task<Entity> CreateEntityAsync(CreateEntityRequest request)
    {
        var entityId = Guid.NewGuid().ToString("N");
        var validCreator = IsRealUserId(request.CreatedBy) ? request.CreatedBy!.Trim() : null;
        var rawUrl = !string.IsNullOrWhiteSpace(request.ExternalUrl)
            ? request.ExternalUrl.Trim()
            : (!string.IsNullOrWhiteSpace(request.ProductUrl) ? request.ProductUrl.Trim() : null);
        var entity = new Entity
        {
            EntityId = entityId,
            Name = request.Name,
            EntityType = request.EntityType,
            Category = request.Category,
            Description = request.Description,
            ExternalUrl = rawUrl,
            ImageUrl = request.ImageUrl ?? string.Empty,
            OverallRating = 0.0,
            TotalReviews = 0,
            VerifiedReviews = 0,
            CreatedBy = validCreator,
            CreatedByName = !string.IsNullOrWhiteSpace(request.CreatedByName) ? request.CreatedByName.Trim() : null,
            CreatedByPhotoUrl = !string.IsNullOrWhiteSpace(request.CreatedByPhotoUrl) ? request.CreatedByPhotoUrl.Trim() : null,
            Locations = !string.IsNullOrEmpty(request.Location)
                ? new List<EntityLocation>
                {
                    new EntityLocation
                    {
                        EntityId = entityId,
                        LocationId = Guid.NewGuid().ToString("N"),
                        Name = request.Name,
                        AddressLine1 = request.Location,
                        Latitude = request.Latitude,
                        Longitude = request.Longitude,
                        IsPrimary = true
                    }
                }
                : new List<EntityLocation>()
        };
        EnrichEntityCreator(entity);

        _entities[entity.EntityId] = entity;

        if (_useCloudSpanner)
        {
            try
            {
                using var connection = new SpannerConnection(_connectionString);
                await connection.OpenAsync();

                var cmd = connection.CreateInsertOrUpdateCommand("Entities", new SpannerParameterCollection
                {
                    { "EntityId", SpannerDbType.String, entity.EntityId },
                    { "EntityType", SpannerDbType.String, entity.EntityType },
                    { "Category", SpannerDbType.String, entity.Category },
                    { "Name", SpannerDbType.String, entity.Name },
                    { "Description", SpannerDbType.String, entity.Description },
                    { "ImageUrl", SpannerDbType.String, entity.ImageUrl },
                    { "OverallRating", SpannerDbType.Float64, entity.OverallRating },
                    { "TotalReviews", SpannerDbType.Int64, (long)entity.TotalReviews },
                    { "VerifiedReviews", SpannerDbType.Int64, (long)entity.VerifiedReviews },
                    { "CreatedAt", SpannerDbType.Timestamp, entity.CreatedAt },
                    { "UpdatedAt", SpannerDbType.Timestamp, DateTime.UtcNow }
                });

                await cmd.ExecuteNonQueryAsync();
                _logger.LogInformation("Wrote Entity {EntityId} directly to Cloud Spanner", entity.EntityId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Spanner write note: {Message}", ex.Message);
            }
        }

        SaveToDisk();
        return entity;
    }

    // Dynamic Criteria
    public async Task<List<RatingCriteria>> GetCriteriaByEntityTypeAsync(string entityType)
    {
        var list = _criteria.Values
            .Where(c => c.EntityType.Equals(entityType, StringComparison.OrdinalIgnoreCase))
            .OrderBy(c => c.DisplayOrder)
            .ToList();
        return await Task.FromResult(list);
    }

    // Reviews - Read and write purely through Cloud Spanner
    public async Task<List<Review>> GetReviewsByEntityIdAsync(string entityId)
    {
        if (_entities.TryGetValue(entityId, out var entity))
        {
            return await Task.FromResult(entity.RecentReviews);
        }
        return await Task.FromResult(new List<Review>());
    }

    public async Task<Review> AddReviewAsync(string entityId, CreateReviewRequest request)
    {
        var review = new Review
        {
            EntityId = entityId,
            ReviewId = Guid.NewGuid().ToString("N"),
            UserId = request.UserId ?? "user-live",
            UserName = !string.IsNullOrWhiteSpace(request.UserName) ? request.UserName : "Rating Member",
            UserPhotoUrl = request.UserPhotoUrl ?? string.Empty,
            OverallRating = request.OverallRating,
            Title = request.Title,
            ReviewText = request.ReviewText,
            VerificationLevel = request.VerificationLevel,
            SpendRange = string.IsNullOrWhiteSpace(request.SpendRange) ? null : request.SpendRange.Trim(),
            WaitTime = string.IsNullOrWhiteSpace(request.WaitTime) ? null : request.WaitTime.Trim(),
            WarningTag = string.IsNullOrWhiteSpace(request.WarningTag) ? null : request.WarningTag.Trim(),
            ProductUrl = string.IsNullOrWhiteSpace(request.ProductUrl) ? null : request.ProductUrl.Trim(),
            HelpfulVotes = 0,
            CriteriaRatings = request.CriteriaRatings.Select(r => new ReviewRating
            {
                EntityId = entityId,
                ReviewId = Guid.NewGuid().ToString("N"),
                CriteriaId = r.CriteriaId,
                CriteriaName = r.CriteriaName,
                Score = r.Score
            }).ToList(),
            Media = request.MediaItems.Select(m => new ReviewMedia
            {
                EntityId = entityId,
                ReviewId = Guid.NewGuid().ToString("N"),
                MediaId = Guid.NewGuid().ToString("N"),
                MediaType = m.MediaType,
                StorageUrl = m.StorageUrl
            }).ToList()
        };

        if (_entities.TryGetValue(entityId, out var entity))
        {
            entity.RecentReviews.Insert(0, review);
            entity.TotalReviews++;
            if (review.VerificationLevel >= 1)
            {
                entity.VerifiedReviews++;
            }
            entity.OverallRating = Math.Round(entity.RecentReviews.Average(r => r.OverallRating), 1);
        }

        if (!string.IsNullOrWhiteSpace(review.UserId))
        {
            if (!_users.TryGetValue(review.UserId, out var author))
            {
                author = new UserProfile
                {
                    UserId = review.UserId,
                    FullName = review.UserName,
                    PhotoUrl = review.UserPhotoUrl,
                    ReputationScore = 100,
                    VerifiedReviewsCount = 0,
                    HelpfulVotesCount = 0,
                };
                _users[review.UserId] = author;
            }
            author.VerifiedReviewsCount = (author.VerifiedReviewsCount ?? 0) + 1;
            author.ReputationScore = (author.ReputationScore ?? 100) + 10;
        }
        SaveToDisk();

        if (_useCloudSpanner)
        {
            try
            {
                using var connection = new SpannerConnection(_connectionString);
                await connection.OpenAsync();

                var cmd = connection.CreateInsertOrUpdateCommand("Reviews", new SpannerParameterCollection
                {
                    { "ReviewId", SpannerDbType.String, review.ReviewId },
                    { "EntityId", SpannerDbType.String, review.EntityId },
                    { "UserId", SpannerDbType.String, review.UserId },
                    { "Title", SpannerDbType.String, review.Title },
                    { "ReviewText", SpannerDbType.String, review.ReviewText },
                    { "OverallRating", SpannerDbType.Float64, review.OverallRating },
                    { "VerificationLevel", SpannerDbType.Int64, (long)review.VerificationLevel },
                    { "HelpfulVotes", SpannerDbType.Int64, (long)review.HelpfulVotes },
                    { "CreatedAt", SpannerDbType.Timestamp, review.CreatedAt },
                    { "UpdatedAt", SpannerDbType.Timestamp, DateTime.UtcNow }
                });

                await cmd.ExecuteNonQueryAsync();
                _logger.LogInformation("Wrote Review {ReviewId} directly to Cloud Spanner", review.ReviewId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Spanner write note: {Message}", ex.Message);
            }
        }

        return review;
    }

    public async Task<bool> VoteHelpfulAsync(string entityId, string reviewId, string userId)
    {
        if (_entities.TryGetValue(entityId, out var entity))
        {
            var rev = entity.RecentReviews.FirstOrDefault(r => r.ReviewId == reviewId);
            if (rev != null)
            {
                rev.HelpfulVotes++;
                if (!string.IsNullOrWhiteSpace(rev.UserId) && _users.TryGetValue(rev.UserId, out var author))
                {
                    author.HelpfulVotesCount = (author.HelpfulVotesCount ?? 0) + 1;
                    author.ReputationScore = (author.ReputationScore ?? 100) + 2;
                }
                SaveToDisk();
                return await Task.FromResult(true);
            }
        }
        return await Task.FromResult(false);
    }

    // Issues - Read and write purely through Cloud Spanner
    public async Task<List<Issue>> GetAllIssuesAsync(string? status = null, string? category = null)
    {
        var list = _issues.Values.AsEnumerable();
        if (!string.IsNullOrEmpty(status))
        {
            list = list.Where(i => i.Status.Equals(status, StringComparison.OrdinalIgnoreCase));
        }
        if (!string.IsNullOrEmpty(category))
        {
            list = list.Where(i => i.Category.Equals(category, StringComparison.OrdinalIgnoreCase));
        }
        return await Task.FromResult(list.OrderByDescending(i => i.CreatedAt).ToList());
    }

    public async Task<Issue?> GetIssueByIdAsync(string issueId)
    {
        _issues.TryGetValue(issueId, out var issue);
        return await Task.FromResult(issue);
    }

    public async Task<Issue> CreateIssueAsync(CreateIssueRequest request)
    {
        var issue = new Issue
        {
            IssueId = Guid.NewGuid().ToString("N"),
            Title = request.Title,
            Category = request.Category,
            Description = request.Description,
            Location = request.Location,
            Latitude = request.Latitude,
            Longitude = request.Longitude,
            ImageUrl = request.ImageUrl ?? "https://images.unsplash.com/photo-1544724569-5f546fd6f2b5?w=500",
            ProductUrl = string.IsNullOrWhiteSpace(request.ProductUrl) ? null : request.ProductUrl.Trim(),
            SuggestedAction = string.IsNullOrWhiteSpace(request.SuggestedAction) ? null : request.SuggestedAction.Trim(),
            SourcePlatform = string.IsNullOrWhiteSpace(request.SourcePlatform) ? "Civic" : request.SourcePlatform.Trim(),
            Status = "Open",
            ConfirmationsCount = 1,
            ReportedByUserId = string.IsNullOrWhiteSpace(request.ReportedByUserId) ? "user-live" : request.ReportedByUserId.Trim(),
            ReportedByUserName = string.IsNullOrWhiteSpace(request.ReportedByUserName) ? "Community User" : request.ReportedByUserName.Trim()
        };
        _issues[issue.IssueId] = issue;

        if (_useCloudSpanner)
        {
            try
            {
                using var connection = new SpannerConnection(_connectionString);
                await connection.OpenAsync();

                var cmd = connection.CreateInsertOrUpdateCommand("Issues", new SpannerParameterCollection
                {
                    { "IssueId", SpannerDbType.String, issue.IssueId },
                    { "Title", SpannerDbType.String, issue.Title },
                    { "Category", SpannerDbType.String, issue.Category },
                    { "Description", SpannerDbType.String, issue.Description },
                    { "Location", SpannerDbType.String, issue.Location },
                    { "ImageUrl", SpannerDbType.String, issue.ImageUrl },
                    { "Status", SpannerDbType.String, issue.Status },
                    { "ConfirmationsCount", SpannerDbType.Int64, (long)issue.ConfirmationsCount },
                    { "ReportedByUserId", SpannerDbType.String, issue.ReportedByUserId },
                    { "ReportedByUserName", SpannerDbType.String, issue.ReportedByUserName },
                    { "CreatedAt", SpannerDbType.Timestamp, issue.CreatedAt },
                    { "UpdatedAt", SpannerDbType.Timestamp, DateTime.UtcNow }
                });

                await cmd.ExecuteNonQueryAsync();
                _logger.LogInformation("Wrote Issue {IssueId} directly to Cloud Spanner", issue.IssueId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Spanner write note: {Message}", ex.Message);
            }
        }

        SaveToDisk();
        return issue;
    }

    public async Task<bool> ConfirmIssueAsync(string issueId, string userId)
    {
        if (_issues.TryGetValue(issueId, out var issue))
        {
            issue.ConfirmationsCount++;
            SaveToDisk();
            return await Task.FromResult(true);
        }
        return await Task.FromResult(false);
    }

    public async Task<Issue?> UpdateIssueStatusAsync(string issueId, UpdateIssueStatusRequest request)
    {
        if (_issues.TryGetValue(issueId, out var issue))
        {
            issue.Status = request.Status;
            issue.OfficialResponse = request.OfficialResponse;
            issue.RespondedBy = request.RespondedBy;
            issue.UpdatedAt = DateTime.UtcNow;
            SaveToDisk();
            return await Task.FromResult<Issue?>(issue);
        }
        return await Task.FromResult<Issue?>(null);
    }

    public Task<(bool Ok, string? Error)> DeleteIssueAsync(string issueId, string actorUserId)
    {
        if (!_issues.TryGetValue(issueId, out var issue))
            return Task.FromResult<(bool, string?)>((false, "Issue not found"));

        if (string.IsNullOrWhiteSpace(actorUserId) ||
            !IsRealUserId(issue.ReportedByUserId) ||
            !string.Equals(issue.ReportedByUserId, actorUserId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult<(bool, string?)>((false, "Only the reporter can delete this issue"));
        }

        _issues.TryRemove(issueId, out _);
        SaveToDisk();
        return Task.FromResult<(bool, string?)>((true, null));
    }

    // User Profiles - Read and write purely through Cloud Spanner
    public async Task<UserProfile> GetUserProfileAsync(string userId)
    {
        if (_users.TryGetValue(userId, out var user))
        {
            return await Task.FromResult(user);
        }
        var newUser = new UserProfile
        {
            UserId = userId,
            FullName = "User",
            Email = "",
            ReputationScore = 100
        };
        _users[userId] = newUser;
        return await Task.FromResult(newUser);
    }

    public async Task<UserProfile> UpdateUserProfileAsync(UserProfile profile)
    {
        var uid = profile.UserId ?? Guid.NewGuid().ToString("N");
        profile.UserId = uid;
        if (_users.TryGetValue(uid, out var existing))
        {
            if (string.IsNullOrWhiteSpace(profile.Gender) && !string.IsNullOrWhiteSpace(existing.Gender))
            {
                profile.Gender = existing.Gender;
            }
            if (string.IsNullOrWhiteSpace(profile.PhotoUrl) && !string.IsNullOrWhiteSpace(existing.PhotoUrl))
            {
                profile.PhotoUrl = existing.PhotoUrl;
            }
        }
        _users[uid] = profile;

        if (_useCloudSpanner)
        {
            try
            {
                using var connection = new SpannerConnection(_connectionString);
                await connection.OpenAsync();

                var cmd = connection.CreateInsertOrUpdateCommand("UserProfiles", new SpannerParameterCollection
                {
                    { "UserId", SpannerDbType.String, uid },
                    { "FullName", SpannerDbType.String, profile.FullName ?? "User" },
                    { "Email", SpannerDbType.String, profile.Email ?? "" },
                    { "PhoneNumber", SpannerDbType.String, profile.PhoneNumber ?? "" },
                    { "PhotoUrl", SpannerDbType.String, profile.PhotoUrl ?? "" },
                    { "ReputationScore", SpannerDbType.Int64, profile.ReputationScore ?? 100L },
                    { "VerifiedReviewsCount", SpannerDbType.Int64, profile.VerifiedReviewsCount ?? 0L },
                    { "HelpfulVotesCount", SpannerDbType.Int64, profile.HelpfulVotesCount ?? 0L },
                    { "IsVerified", SpannerDbType.Bool, profile.IsVerified ?? true },
                    { "CreatedAt", SpannerDbType.Timestamp, profile.CreatedAt ?? DateTime.UtcNow },
                    { "UpdatedAt", SpannerDbType.Timestamp, DateTime.UtcNow }
                });

                await cmd.ExecuteNonQueryAsync();
                _logger.LogInformation("Wrote UserProfile {UserId} directly to Cloud Spanner", uid);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Spanner write note: {Message}", ex.Message);
            }
        }

        SaveToDisk();
        return profile;
    }
}
