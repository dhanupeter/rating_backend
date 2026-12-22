using Microsoft.AspNetCore.Mvc;
using Rating.API.Services;

namespace Rating.API.Controllers;

[ApiController]
[Route("api/analytics")]
public class AnalyticsController(IBigQueryAnalyticsService analyticsService) : ControllerBase
{
    [HttpGet("summary")]
    public async Task<ActionResult<AnalyticsSummaryResponse>> GetSummary(CancellationToken ct)
    {
        var summary = await analyticsService.GetSummaryAsync(ct);
        return Ok(summary);
    }

    [HttpPost("events")]
    public async Task<IActionResult> TrackEvent([FromBody] RatingAnalyticsEvent ev, CancellationToken ct)
    {
        var streamed = await analyticsService.TrackEventAsync(ev, ct);
        return Ok(new { tracked = true, streamedToBigQuery = streamed });
    }
}
