using Google.Cloud.BigQuery.V2;

namespace Rating.API.Services;

public record RatingAnalyticsEvent(
    string EntityId,
    string EntityName,
    string EntityType,
    string Location,
    double Rating,
    string? UserId,
    string EventType = "RATING_SUBMITTED");

public record AnalyticsSummaryResponse(
    string ProjectId,
    string DataSource,
    int TotalEvents,
    double AverageRating,
    Dictionary<string, double> CategoryRatioPercent,
    DateTime GeneratedAtUtc);

public interface IBigQueryAnalyticsService
{
    Task<bool> TrackEventAsync(RatingAnalyticsEvent ev, CancellationToken ct);
    Task<AnalyticsSummaryResponse> GetSummaryAsync(CancellationToken ct);
}

public class BigQueryAnalyticsService(
    IConfiguration configuration,
    ISpannerService spannerService,
    ILogger<BigQueryAnalyticsService> logger) : IBigQueryAnalyticsService
{
    private string ProjectId => configuration["BigQuery:ProjectId"] ?? "rating-495c2";
    private string DatasetId => configuration["BigQuery:DatasetId"] ?? "rating_analytics";
    private string TableId => configuration["BigQuery:TableId"] ?? "rating_events";
    private bool Enabled => configuration.GetValue("BigQuery:Enabled", false);
    private long MaxBytesBilled => configuration.GetValue("BigQuery:MaxBytesBilled", 50_000_000L);

    public async Task<bool> TrackEventAsync(RatingAnalyticsEvent ev, CancellationToken ct)
    {
        if (!Enabled)
        {
            logger.LogDebug("BigQuery disabled (local mode). Skipping event {EventType} for {EntityId}.",
                ev.EventType, ev.EntityId);
            return false;
        }

        try
        {
            var client = await BigQueryClient.CreateAsync(ProjectId);
            var row = new BigQueryInsertRow(insertId: Guid.NewGuid().ToString("N"))
            {
                ["event_id"] = Guid.NewGuid().ToString("N"),
                ["event_type"] = ev.EventType,
                ["entity_id"] = ev.EntityId,
                ["entity_name"] = ev.EntityName,
                ["entity_type"] = ev.EntityType.ToUpperInvariant(),
                ["location"] = ev.Location,
                ["rating"] = ev.Rating,
                ["user_id"] = ev.UserId ?? "anonymous",
                ["occurred_at"] = DateTime.UtcNow,
                ["created_at"] = DateTime.UtcNow,
                ["created_by"] = ev.UserId ?? "api-system",
                ["modified_at"] = DateTime.UtcNow,
                ["modified_by"] = ev.UserId ?? "api-system",
                ["modify_reason"] = ev.EventType
            };

            await client.InsertRowsAsync(DatasetId, TableId, [row], cancellationToken: ct);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to stream analytics event to BigQuery ({Project}.{Dataset}.{Table}).",
                ProjectId, DatasetId, TableId);
            return false;
        }
    }

    public async Task<AnalyticsSummaryResponse> GetSummaryAsync(CancellationToken ct)
    {
        if (Enabled)
        {
            try
            {
                var client = await BigQueryClient.CreateAsync(ProjectId);
                var sql = $"""
                    SELECT
                        entity_type,
                        COUNT(*) AS cnt,
                        AVG(rating) AS avg_rating
                    FROM `{ProjectId}.{DatasetId}.{TableId}`
                    GROUP BY entity_type
                    """;

                var rows = await client.ExecuteQueryAsync(
                    sql,
                    parameters: null,
                    new QueryOptions { MaximumBytesBilled = MaxBytesBilled },
                    cancellationToken: ct);

                var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                double weightedSum = 0;
                int total = 0;

                foreach (var row in rows)
                {
                    var type = row["entity_type"]?.ToString() ?? "PLACE";
                    var cnt = Convert.ToInt32(row["cnt"]);
                    var avg = row["avg_rating"] is null ? 0.0 : Convert.ToDouble(row["avg_rating"]);
                    counts[type] = cnt;
                    weightedSum += avg * cnt;
                    total += cnt;
                }

                var ratios = total == 0
                    ? new Dictionary<string, double>()
                    : counts.ToDictionary(kv => kv.Key, kv => Math.Round((kv.Value * 100.0) / total, 1));

                return new AnalyticsSummaryResponse(
                    ProjectId: ProjectId,
                    DataSource: "BigQuery",
                    TotalEvents: total,
                    AverageRating: total == 0 ? 0.0 : Math.Round(weightedSum / total, 2),
                    CategoryRatioPercent: ratios,
                    GeneratedAtUtc: DateTime.UtcNow);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "BigQuery summary query failed; falling back to runtime entities.");
            }
        }

        // Local / Spark fallback computed from current runtime store
        var entities = await spannerService.GetAllEntitiesAsync();
        if (entities.Count == 0)
        {
            return new AnalyticsSummaryResponse(
                ProjectId: ProjectId,
                DataSource: "Local-Fallback",
                TotalEvents: 0,
                AverageRating: 0.0,
                CategoryRatioPercent: new Dictionary<string, double>
                {
                    ["PLACE"] = 45.0,
                    ["SERVICE"] = 25.0,
                    ["PRODUCT"] = 20.0,
                    ["PUBLIC"] = 10.0
                },
                GeneratedAtUtc: DateTime.UtcNow);
        }

        var grouped = entities
            .GroupBy(e => e.EntityType.ToUpperInvariant())
            .ToDictionary(g => g.Key, g => Math.Round((g.Count() * 100.0) / entities.Count, 1));

        return new AnalyticsSummaryResponse(
            ProjectId: ProjectId,
            DataSource: "Local-Fallback",
            TotalEvents: (int)entities.Sum(e => e.TotalReviews),
            AverageRating: Math.Round(entities.Average(e => e.OverallRating), 2),
            CategoryRatioPercent: grouped,
            GeneratedAtUtc: DateTime.UtcNow);
    }
}
