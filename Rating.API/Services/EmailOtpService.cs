using System.Collections.Concurrent;
using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;

namespace Rating.API.Services;

public record OtpSendResult(bool Success, string Message, int RetryAfterSeconds = 0);
public record OtpVerifyResult(bool Success, string Message, string? UserId = null, string? Email = null);

public interface IEmailOtpService
{
    Task<OtpSendResult> SendOtpAsync(string email, CancellationToken ct);
    OtpVerifyResult VerifyOtp(string email, string code);
}

/// <summary>
/// Email OTP login for non-Gmail addresses.
/// - 6-digit code from a cryptographic RNG, stored only as a SHA-256 hash
/// - Expires after 5 minutes, max 5 wrong attempts, 60s resend cooldown
/// - Sends via SMTP (config section "Smtp"). If SMTP is not configured and the
///   environment is Development, the code is written to the server log instead.
/// </summary>
public class EmailOtpService(
    IConfiguration configuration,
    IHostEnvironment environment,
    ILogger<EmailOtpService> logger) : IEmailOtpService
{
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(60);
    private const int MaxAttempts = 5;

    private sealed class OtpEntry
    {
        public required byte[] CodeHash { get; init; }
        public DateTime ExpiresAtUtc { get; init; }
        public DateTime SentAtUtc { get; init; }
        public int FailedAttempts { get; set; }
    }

    private readonly ConcurrentDictionary<string, OtpEntry> _entries = new();

    public async Task<OtpSendResult> SendOtpAsync(string email, CancellationToken ct)
    {
        var normalized = Normalize(email);

        if (_entries.TryGetValue(normalized, out var existing))
        {
            var wait = existing.SentAtUtc + ResendCooldown - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                return new OtpSendResult(false, "Please wait before requesting a new code.", (int)Math.Ceiling(wait.TotalSeconds));
            }
        }

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var now = DateTime.UtcNow;

        var smtpHost = configuration["Smtp:Host"];
        if (!string.IsNullOrWhiteSpace(smtpHost))
        {
            try
            {
                await SendEmailAsync(normalized, code, ct);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to send OTP email to {Email}", normalized);
                return new OtpSendResult(false, "Could not send the verification email. Please try again later.");
            }
        }
        else if (environment.IsDevelopment())
        {
            logger.LogWarning("SMTP not configured. DEV-ONLY OTP for {Email}: {Code}", normalized, code);
        }
        else
        {
            logger.LogError("SMTP is not configured; cannot send OTP emails in {Env}.", environment.EnvironmentName);
            return new OtpSendResult(false, "Email verification is temporarily unavailable.");
        }

        _entries[normalized] = new OtpEntry
        {
            CodeHash = Hash(normalized, code),
            ExpiresAtUtc = now + CodeLifetime,
            SentAtUtc = now
        };

        return new OtpSendResult(true, "Verification code sent.");
    }

    public OtpVerifyResult VerifyOtp(string email, string code)
    {
        var normalized = Normalize(email);

        if (!_entries.TryGetValue(normalized, out var entry))
        {
            return new OtpVerifyResult(false, "No active code. Please request a new one.");
        }

        if (DateTime.UtcNow > entry.ExpiresAtUtc)
        {
            _entries.TryRemove(normalized, out _);
            return new OtpVerifyResult(false, "Code expired. Please request a new one.");
        }

        if (entry.FailedAttempts >= MaxAttempts)
        {
            _entries.TryRemove(normalized, out _);
            return new OtpVerifyResult(false, "Too many attempts. Please request a new code.");
        }

        var candidate = Hash(normalized, (code ?? string.Empty).Trim());
        if (!CryptographicOperations.FixedTimeEquals(candidate, entry.CodeHash))
        {
            entry.FailedAttempts++;
            var left = MaxAttempts - entry.FailedAttempts;
            return new OtpVerifyResult(false, left > 0 ? $"Incorrect code. {left} attempt(s) left." : "Too many attempts. Please request a new code.");
        }

        _entries.TryRemove(normalized, out _);
        return new OtpVerifyResult(true, "Verified.", StableUserId(normalized), normalized);
    }

    private async Task SendEmailAsync(string to, string code, CancellationToken ct)
    {
        var host = configuration["Smtp:Host"]!;
        var port = configuration.GetValue("Smtp:Port", 587);
        var user = configuration["Smtp:Username"];
        var pass = configuration["Smtp:Password"];
        var from = configuration["Smtp:From"] ?? user ?? "no-reply@rateanything.app";
        var enableSsl = configuration.GetValue("Smtp:EnableSsl", true);

        using var client = new SmtpClient(host, port) { EnableSsl = enableSsl };
        if (!string.IsNullOrWhiteSpace(user))
        {
            client.Credentials = new NetworkCredential(user, pass);
        }

        using var message = new MailMessage(from, to)
        {
            Subject = $"Your Rate Anything code: {code}",
            Body = $"Your verification code is {code}.\n\nIt expires in 5 minutes. If you didn't request this, you can ignore this email."
        };

        await client.SendMailAsync(message, ct);
    }

    private static string Normalize(string email) => email.Trim().ToLowerInvariant();

    private static byte[] Hash(string email, string code) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"{email}:{code}"));

    private static string StableUserId(string email)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(email));
        return "email-" + Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }
}
