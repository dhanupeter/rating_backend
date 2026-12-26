using Microsoft.AspNetCore.Mvc;
using Rating.API.Services;

namespace Rating.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class NotificationsController : ControllerBase
{
    private readonly INotificationService _notificationService;
    private readonly IEngagementService _engagementService;

    public NotificationsController(INotificationService notificationService, IEngagementService engagementService)
    {
        _notificationService = notificationService;
        _engagementService = engagementService;
    }

    [HttpGet]
    public async Task<ActionResult<List<NotificationRecord>>> GetNotifications([FromQuery] string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return BadRequest(new { message = "userId is required" });
        return Ok(await _engagementService.GetNotificationsAsync(userId));
    }

    [HttpPut("{id}/read")]
    public async Task<ActionResult> MarkRead(string id, [FromQuery] string userId)
    {
        var ok = await _engagementService.MarkNotificationReadAsync(userId, id);
        if (!ok) return NotFound(new { message = "Notification not found" });
        return Ok(new { success = true });
    }

    [HttpPut("read-all")]
    public async Task<ActionResult> MarkAllRead([FromQuery] string userId)
    {
        var count = await _engagementService.MarkAllNotificationsReadAsync(userId);
        return Ok(new { success = true, updated = count });
    }

    [HttpPost("send")]
    public async Task<ActionResult> SendNotification([FromBody] SendNotificationDto dto)
    {
        var result = await _notificationService.SendPushNotificationAsync(
            title: dto.Title,
            body: dto.Body,
            topic: dto.Topic,
            deviceToken: dto.DeviceToken,
            data: dto.Data
        );

        return Ok(new { success = result, message = "Notification queued for delivery" });
    }
}

public class SendNotificationDto
{
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string? Topic { get; set; }
    public string? DeviceToken { get; set; }
    public Dictionary<string, string>? Data { get; set; }
}
