using Microsoft.AspNetCore.Mvc;
using Rating.API.DTOs;
using Rating.API.Models;
using Rating.API.Services;

namespace Rating.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class IssuesController : ControllerBase
{
    private readonly ISpannerService _spannerService;
    private readonly IEngagementService _engagementService;
    private readonly IBigQueryWriter _bq;

    public IssuesController(ISpannerService spannerService, IEngagementService engagementService, IBigQueryWriter bq)
    {
        _spannerService = spannerService;
        _engagementService = engagementService;
        _bq = bq;
    }

    [HttpGet]
    public async Task<ActionResult<List<Issue>>> GetAll([FromQuery] string? status, [FromQuery] string? category)
    {
        var issues = await _spannerService.GetAllIssuesAsync(status, category);
        return Ok(issues);
    }

    [HttpGet("{id}")]
    public async Task<ActionResult<Issue>> GetById(string id)
    {
        var issue = await _spannerService.GetIssueByIdAsync(id);
        if (issue == null) return NotFound(new { message = $"Issue {id} not found" });
        return Ok(issue);
    }

    [HttpPost]
    public async Task<ActionResult<Issue>> Create([FromBody] CreateIssueRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Description))
        {
            return BadRequest(new { message = "Title and Description are required" });
        }

        var issue = await _spannerService.CreateIssueAsync(request);

        _ = _bq.InsertRowAsync("rating_raw", "issues", new Dictionary<string, object?>
        {
            ["issue_id"] = issue.IssueId,
            ["user_id"] = request.ReportedByUserId ?? "unknown",
            ["category"] = issue.Category,
            ["title"] = issue.Title,
            ["description"] = issue.Description,
            ["location_label"] = issue.Location,
            ["severity"] = "MEDIUM",
            ["status"] = issue.Status ?? "OPEN",
            ["confirmations_count"] = issue.ConfirmationsCount,
        }, request.ReportedByUserId ?? "api-user", "ISSUE_CREATED");

        if (!string.IsNullOrWhiteSpace(request.ReportedByUserId))
        {
            await _engagementService.CreateNotificationAsync(new NotificationRecord
            {
                UserId = request.ReportedByUserId,
                Title = "Report Submitted",
                Body = $"Your report \"{issue.Title}\" is live for community updates.",
                DetailMessage = issue.Description ?? string.Empty,
                Type = "REPORT",
                ActorUserId = request.ReportedByUserId,
                TargetType = "ISSUE",
                TargetId = issue.IssueId,
                Location = issue.Location,
            });
        }

        return CreatedAtAction(nameof(GetById), new { id = issue.IssueId }, issue);
    }

    [HttpPost("{id}/confirm")]
    public async Task<ActionResult> Confirm(string id, [FromQuery] string userId)
    {
        var success = await _spannerService.ConfirmIssueAsync(id, userId);
        if (!success) return NotFound(new { message = "Issue not found" });
        return Ok(new { success = true });
    }

    [HttpPatch("{id}/status")]
    public async Task<ActionResult<Issue>> UpdateStatus(string id, [FromBody] UpdateIssueStatusRequest request)
    {
        var updated = await _spannerService.UpdateIssueStatusAsync(id, request);
        if (updated == null) return NotFound(new { message = "Issue not found" });

        if (!string.IsNullOrWhiteSpace(updated.ReportedByUserId))
        {
            await _engagementService.CreateNotificationAsync(new NotificationRecord
            {
                UserId = updated.ReportedByUserId,
                Title = $"Issue Status: {updated.Status}",
                Body = $"\"{updated.Title}\" was updated to {updated.Status}.",
                DetailMessage = request.OfficialResponse ?? $"Status changed to {updated.Status}.",
                Type = "ISSUE_VERIFY",
                TargetType = "ISSUE",
                TargetId = updated.IssueId,
                Location = updated.Location,
            });
        }

        return Ok(updated);
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(string id, [FromQuery] string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return BadRequest(new { message = "userId is required" });
        }
        var (ok, error) = await _spannerService.DeleteIssueAsync(id, userId.Trim());
        if (!ok)
        {
            return error == "Issue not found"
                ? NotFound(new { message = error })
                : StatusCode(403, new { message = error });
        }
        return Ok(new { success = true, deleted = true, issueId = id });
    }
}
