using System.Text.RegularExpressions;

namespace PUPaperTracker.Helpers;

public static class IdNumberRules
{
    // Students: 9 digits + 2 letters + 1 digit, e.g. 202609786MN0
    private const string StudentPattern = @"^\d{9}[A-Z]{2}\d$";

    // Faculty / admin: 4-20 letters or digits, e.g. ADMIN001
    private const string StaffPattern = @"^[A-Z0-9]{4,20}$";

    // IDs are always stored and compared in UPPERCASE
    public static string Normalize(string id) => id.Trim().ToUpperInvariant();

    public static bool IsValidStudent(string id) => Regex.IsMatch(id, StudentPattern);

    public static bool IsValidStaff(string id) => Regex.IsMatch(id, StaffPattern);
}
