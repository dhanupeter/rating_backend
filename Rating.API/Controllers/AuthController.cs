using System.Net.Mail;
using Microsoft.AspNetCore.Mvc;
using Rating.API.Services;

namespace Rating.API.Controllers;

public record EmailOtpRequest(string Email);
public record EmailOtpVerifyRequest(string Email, string Code);

[ApiController]
[Route("api/auth")]
public class AuthController(IEmailOtpService otpService, IBigQueryWriter bq) : ControllerBase
{
    [HttpPost("email-otp/send")]
    public async Task<IActionResult> SendEmailOtp([FromBody] EmailOtpRequest request, CancellationToken ct)
    {
        if (!IsValidEmail(request.Email))
        {
            return BadRequest(new { message = "Enter a valid email address." });
        }

        if (IsGmail(request.Email))
        {
            return BadRequest(new { message = "Gmail accounts must use 'Continue with Google'." });
        }

        var result = await otpService.SendOtpAsync(request.Email, ct);
        if (!result.Success)
        {
            if (result.RetryAfterSeconds > 0)
            {
                Response.Headers.RetryAfter = result.RetryAfterSeconds.ToString();
                return StatusCode(429, new { message = result.Message, retryAfterSeconds = result.RetryAfterSeconds });
            }
            return StatusCode(503, new { message = result.Message });
        }

        _ = bq.InsertRowAsync("rating_raw", "security_sessions", new Dictionary<string, object?>
        {
            ["session_id"] = Guid.NewGuid().ToString("N"),
            ["user_id"] = request.Email.Trim().ToLowerInvariant(),
            ["email"] = request.Email.Trim().ToLowerInvariant(),
            ["auth_type"] = "CONNECTNEXA_OTP",
            ["action"] = "OTP_SENT",
            ["device_info"] = Request.Headers.UserAgent.ToString(),
        }, request.Email.Trim().ToLowerInvariant(), "OTP_SENT");

        return Ok(new { message = result.Message, expiresInSeconds = 300 });
    }

    [HttpPost("email-otp/verify")]
    public IActionResult VerifyEmailOtp([FromBody] EmailOtpVerifyRequest request)
    {
        if (!IsValidEmail(request.Email) || string.IsNullOrWhiteSpace(request.Code))
        {
            return BadRequest(new { message = "Email and code are required." });
        }

        var result = otpService.VerifyOtp(request.Email, request.Code);
        if (!result.Success)
        {
            _ = bq.InsertRowAsync("rating_raw", "security_sessions", new Dictionary<string, object?>
            {
                ["session_id"] = Guid.NewGuid().ToString("N"),
                ["user_id"] = request.Email.Trim().ToLowerInvariant(),
                ["email"] = request.Email.Trim().ToLowerInvariant(),
                ["auth_type"] = "CONNECTNEXA_OTP",
                ["action"] = "OTP_FAILED",
                ["failure_reason"] = result.Message,
                ["device_info"] = Request.Headers.UserAgent.ToString(),
            }, request.Email.Trim().ToLowerInvariant(), "OTP_FAILED");

            return Unauthorized(new { message = result.Message });
        }

        _ = bq.InsertRowAsync("rating_raw", "security_sessions", new Dictionary<string, object?>
        {
            ["session_id"] = Guid.NewGuid().ToString("N"),
            ["user_id"] = result.UserId,
            ["email"] = result.Email,
            ["auth_type"] = "CONNECTNEXA_OTP",
            ["action"] = "OTP_VERIFIED",
            ["device_info"] = Request.Headers.UserAgent.ToString(),
        }, result.UserId, "OTP_VERIFIED");

        return Ok(new { verified = true, userId = result.UserId, email = result.Email });
    }

    private static bool IsGmail(string email) =>
        email.Trim().EndsWith("@gmail.com", StringComparison.OrdinalIgnoreCase);

    private static bool IsValidEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return false;
        try
        {
            var addr = new MailAddress(email.Trim());
            return addr.Address.Equals(email.Trim(), StringComparison.OrdinalIgnoreCase) && addr.Host.Contains('.');
        }
        catch
        {
            return false;
        }
    }
}
