using Google.Cloud.BigQuery.V2;

namespace Rating.API.Services;

public interface IBigQueryWriter
{
    Task<bool> InsertRowAsync(string datasetId, string tableId, Dictionary<string, object?> values, string? createdBy = null, string? modifyReason = null);
}

public class BigQueryWriter(
    IConfiguration configuration,
    ILogger<BigQueryWriter> logger) : IBigQueryWriter
{
    private string ProjectId => configuration["BigQuery:ProjectId"] ?? "rating-495c2";
    private bool Enabled => configuration.GetValue("BigQuery:Enabled", false);
    private BigQueryClient? _client;
    private readonly SemaphoreSlim _clientLock = new(1, 1);

    private async Task<BigQueryClient?> GetClientAsync()
    {
        if (_client != null) return _client;
        await _clientLock.WaitAsync();
        try
        {
            _client ??= await BigQueryClient.CreateAsync(ProjectId);
            return _client;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not initialize BigQueryClient for project {ProjectId}.", ProjectId);
            return null;
        }
        finally
        {
            _clientLock.Release();
        }
    }

    public async Task<bool> InsertRowAsync(
        string datasetId,
        string tableId,
        Dictionary<string, object?> values,
        string? createdBy = null,
        string? modifyReason = null)
    {
        if (!Enabled)
        {
            return false;
        }

        try
        {
            var client = await GetClientAsync();
            if (client == null) return false;

            var now = DateTime.UtcNow;
            var row = new BigQueryInsertRow(insertId: Guid.NewGuid().ToString("N"));
            foreach (var (k, v) in values)
            {
                if (v != null)
                {
                    row[k] = v;
                }
            }

            if (string.Equals(datasetId, "rating_raw", StringComparison.OrdinalIgnoreCase))
            {
                if (!values.ContainsKey("created_at")) row["created_at"] = now;
                if (!values.ContainsKey("created_by")) row["created_by"] = createdBy ?? "api-system";
                if (!values.ContainsKey("modified_at")) row["modified_at"] = now;
                if (!values.ContainsKey("modified_by")) row["modified_by"] = createdBy ?? "api-system";
                if (!values.ContainsKey("modify_reason") && modifyReason != null) row["modify_reason"] = modifyReason;
            }

            await client.InsertRowsAsync(datasetId, tableId, [row]);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "BigQuery insert failed for {Project}.{Dataset}.{Table}.", ProjectId, datasetId, tableId);
            return false;
        }
    }
}
