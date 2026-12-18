namespace PUPaperTracker.Models;

// V2: one waiting "verify your webmail" request for a student who is signing up.
// Only a hash of the 6-digit code is stored, never the code itself.
public class EmailOtp
{
    public int Id { get; set; }

    // The webmail being verified (always lowercase)
    public string Email { get; set; } = "";

    // Hash of the 6-digit code that was emailed
    public string CodeHash { get; set; } = "";

    // The password the student typed on the Sign Up page, already hashed.
    // It is copied to the student account ONLY after the code is entered correctly.
    public string PendingPasswordHash { get; set; } = "";

    public DateTime ExpiresAt { get; set; }

    // When the last code was sent (used for the resend cooldown)
    public DateTime LastSentAt { get; set; }

    // Wrong codes entered for the current code
    public int FailedAttempts { get; set; }
}
