using System.Security.Claims;
using Microsoft.AspNetCore.Identity;

namespace PUPaperTracker.Helpers;

public static class PasswordHelper
{
    private static readonly PasswordHasher<object> Hasher = new();

    // Turns a plain password into a safe, salted hash (we never store plain passwords)
    public static string Hash(string password) => Hasher.HashPassword(new object(), password);

    public static bool Verify(string hash, string password)
    {
        var result = Hasher.VerifyHashedPassword(new object(), hash, password);
        return result != PasswordVerificationResult.Failed;
    }
}

public static class UserExtensions
{
    // Reads the logged-in user's id from the login cookie
    public static int GetUserId(this ClaimsPrincipal user) =>
        int.Parse(user.FindFirst(ClaimTypes.NameIdentifier)!.Value);
}
