namespace PUPaperTracker.Helpers;

public static class EmailRules
{
    public const string StudentDomain = "iskolarngbayan.pup.edu.ph";
    public const string StaffDomain = "pup.edu.ph";      // faculty and admins

    public static bool IsValidStudent(string email) => HasDomain(email, StudentDomain);

    public static bool IsValidStaff(string email) => HasDomain(email, StaffDomain);

    // The V2 login page takes the webmail of any role: students, faculty or admin
    public static bool IsValidLoginEmail(string email) => IsValidStudent(email) || IsValidStaff(email);

    private static bool HasDomain(string email, string domain)
    {
        var e = email.Trim();
        return e.EndsWith("@" + domain, StringComparison.OrdinalIgnoreCase) && e.Length > domain.Length + 1;
    }
}
