using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PUPaperTracker.Data;
using PUPaperTracker.Helpers;
using PUPaperTracker.Models;

namespace PUPaperTracker.Services;

// The result of "send a code"
public class OtpSendResult
{
    public bool Sent { get; set; }          // a new code was emailed (or printed in the terminal in development)
    public int WaitSeconds { get; set; }    // > 0 when we refused to send because the last code was sent too recently
    public string? Error { get; set; }      // set when the code could not be sent at all
}

// The result of "check the code"
public class OtpCheckResult
{
    public EmailOtp? Otp { get; set; }      // set only when the code was correct
    public string? Error { get; set; }      // set when it was not
}

// V2: creates, emails and checks the 6-digit codes that prove a student owns their webmail.
public class OtpService
{
    public const int CodeMinutes = 10;       // a code works for 10 minutes
    public const int MaxWrongAttempts = 5;   // 5 wrong codes and the code is dead
    public const int ResendSeconds = 60;     // wait this long before another code can be sent

    // Same wording as the Figma "wrong code" screen (it does not say whether the code was wrong or expired)
    private const string InvalidCodeMessage = "Invalid or expired code. Try again or resend a new one.";

    private readonly AppDbContext _db;
    private readonly EmailService _email;
    private readonly IHostEnvironment _env;
    private readonly ILogger<OtpService> _logger;

    public OtpService(AppDbContext db, EmailService email, IHostEnvironment env, ILogger<OtpService> logger)
    {
        _db = db;
        _email = email;
        _env = env;
        _logger = logger;
    }

    public Task<EmailOtp?> FindAsync(string email) =>
        _db.EmailOtps.FirstOrDefaultAsync(o => o.Email == email);

    // How many seconds are left before a new code may be sent (0 = can send now)
    public int SecondsUntilResend(EmailOtp otp)
    {
        var passed = (DateTime.Now - otp.LastSentAt).TotalSeconds;
        return passed >= ResendSeconds ? 0 : (int)Math.Ceiling(ResendSeconds - passed);
    }

    // Sends a new code to the webmail.
    // newPasswordHash: the hashed password from the Sign Up form, or null when this is just a "resend".
    public async Task<OtpSendResult> SendCodeAsync(string email, string fullName, string? newPasswordHash)
    {
        var otp = await FindAsync(email);

        // A resend needs an earlier sign-up to resend for
        if (otp == null && newPasswordHash == null)
            return new OtpSendResult { Error = "Please sign up again to get a new code." };

        // The newest password the student typed always wins
        if (otp != null && newPasswordHash != null)
            otp.PendingPasswordHash = newPasswordHash;

        // Resend cooldown: do not send another email too soon
        if (otp != null)
        {
            var wait = SecondsUntilResend(otp);
            if (wait > 0)
            {
                await _db.SaveChangesAsync();
                return new OtpSendResult { WaitSeconds = wait };
            }
        }

        // Email sending must be set up, except in development where the code is printed in the terminal
        if (!_email.IsConfigured && !_env.IsDevelopment())
            return new OtpSendResult { Error = "Email sending is not set up on this server yet. Ask the department admin for help." };

        // A random 6-digit code (000000 to 999999)
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

        if (otp == null)
        {
            otp = new EmailOtp { Email = email, PendingPasswordHash = newPasswordHash! };
            _db.EmailOtps.Add(otp);
        }
        otp.CodeHash = HashCode(email, code);
        otp.ExpiresAt = DateTime.Now.AddMinutes(CodeMinutes);
        otp.LastSentAt = DateTime.Now;
        otp.FailedAttempts = 0;
        await _db.SaveChangesAsync();

        var body = $"Hello {fullName},\n\n" +
                   $"Your PUPaperTracker verification code is: {code}\n\n" +
                   $"It works for {CodeMinutes} minutes. If you did not sign up, you can ignore this email.";
        var sent = await _email.SendAsync(email, "Your PUPaperTracker verification code", body);

        if (!sent)
        {
            if (!_env.IsDevelopment())
                return new OtpSendResult { Error = "The email could not be sent. Try again later." };

            // Development only: print the code in the terminal window that runs the app
            _logger.LogWarning("Verification code for {Email}: {Code}", email, code);
        }

        return new OtpSendResult { Sent = true };
    }

    // Forgot password: sends a code to an existing account. The new password is set only after the code is
    // correct, so the pending password hash is a random value that is never copied to the account.
    public Task<OtpSendResult> SendResetCodeAsync(string email, string fullName) =>
        SendCodeAsync(email, fullName, PasswordHelper.Hash(Guid.NewGuid().ToString()));

    // Checks the code the student typed
    public async Task<OtpCheckResult> CheckCodeAsync(string email, string code)
    {
        var otp = await FindAsync(email);
        if (otp == null)
            return new OtpCheckResult { Error = "No verification is waiting for this webmail. Please sign up again." };

        if (otp.ExpiresAt < DateTime.Now)
            return new OtpCheckResult { Error = InvalidCodeMessage };

        if (otp.FailedAttempts >= MaxWrongAttempts)
            return new OtpCheckResult { Error = "Too many wrong codes. Resend a new code and try again." };

        var expected = Encoding.UTF8.GetBytes(otp.CodeHash);
        var actual = Encoding.UTF8.GetBytes(HashCode(email, code));
        if (!CryptographicOperations.FixedTimeEquals(expected, actual))
        {
            otp.FailedAttempts++;
            await _db.SaveChangesAsync();

            var left = MaxWrongAttempts - otp.FailedAttempts;
            return new OtpCheckResult
            {
                Error = left > 0 ? InvalidCodeMessage : "Too many wrong codes. Resend a new code and try again."
            };
        }

        return new OtpCheckResult { Otp = otp };
    }

    public async Task RemoveAsync(EmailOtp otp)
    {
        _db.EmailOtps.Remove(otp);
        await _db.SaveChangesAsync();
    }

    // Keyed hash (HMAC) of email + code. The key changes every time the app starts, so even someone who
    // could read the stored hash cannot try all 1,000,000 codes offline.
    private static string HashCode(string email, string code)
    {
        var key = Encoding.UTF8.GetBytes(AppRun.Id);
        var data = Encoding.UTF8.GetBytes(email + ":" + code);
        return Convert.ToHexString(HMACSHA256.HashData(key, data));
    }
}
