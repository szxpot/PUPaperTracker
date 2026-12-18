using System.Security.Cryptography;
using System.Text;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PUPaperTracker.Data;
using PUPaperTracker.Helpers;
using PUPaperTracker.Models;
using PUPaperTracker.Services;

namespace PUPaperTracker.Controllers;

public class AccountController : Controller
{
    private const int MaxFailedAttempts = 5;
    private const int ResetLinkMinutes = 30;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromHours(1);

    private readonly AppDbContext _db;
    private readonly EmailService _email;
    private readonly OtpService _otp;
    private readonly IHostEnvironment _env;
    private readonly ILogger<AccountController> _logger;

    public AccountController(AppDbContext db, EmailService email, OtpService otp, IHostEnvironment env, ILogger<AccountController> logger)
    {
        _db = db;
        _email = email;
        _otp = otp;
        _env = env;
        _logger = logger;
    }

    // ---------- Sign Up (students only): webmail + password, then a 6-digit code ----------
    [HttpGet]
    public IActionResult SignUp() => View(new SignUpViewModel());

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SignUp(SignUpViewModel model)
    {
        var email = model.Email.Trim().ToLowerInvariant();

        if (!string.IsNullOrEmpty(email) && !EmailRules.IsValidStudent(email))
            ModelState.AddModelError(nameof(model.Email), $"Please enter a valid @{EmailRules.StudentDomain} webmail address");

        if (!ModelState.IsValid) return View(model);

        // The webmail must belong to a student record (this is how we find the student's name and ID number)
        var student = await _db.Users.FirstOrDefaultAsync(u => u.Email == email && u.Role == UserRole.Student && !u.IsDeleted);
        if (student == null)
        {
            ModelState.AddModelError(nameof(model.Email), "This webmail is not in the student records. Ask the department admin.");
            return View(model);
        }
        if (student.IsEmailVerified)
        {
            ModelState.AddModelError(nameof(model.Email), "This webmail already has an account. Log in instead.");
            return View(model);
        }

        // Nothing is saved on the account yet: the hashed password waits in the OTP record until the code is correct
        var result = await _otp.SendCodeAsync(email, student.FullName, PasswordHelper.Hash(model.Password));
        if (result.Error != null)
        {
            ModelState.AddModelError(nameof(model.Email), result.Error);
            return View(model);
        }

        if (result.Sent)
            TempData["Info"] = _email.IsConfigured
                ? "We sent a 6-digit code to your webmail."
                : "Development mode: the code was printed in the terminal window that runs the app.";
        else
            TempData["Info"] = $"A code was already sent. You can ask for a new one in {result.WaitSeconds} seconds.";

        return RedirectToAction(nameof(VerifyEmail), new { email });
    }

    // ---------- Email verification (OTP) ----------
    [HttpGet]
    public async Task<IActionResult> VerifyEmail(string? email)
    {
        var address = (email ?? "").Trim().ToLowerInvariant();
        var otp = string.IsNullOrEmpty(address) ? null : await _otp.FindAsync(address);
        if (otp == null)
        {
            TempData["Error"] = "Create your password first, then we can send you a code.";
            return RedirectToAction(nameof(SignUp));
        }

        ViewBag.WaitSeconds = _otp.SecondsUntilResend(otp);
        return View(new VerifyOtpViewModel { Email = address });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> VerifyEmail(VerifyOtpViewModel model)
    {
        var address = model.Email.Trim().ToLowerInvariant();
        model.Email = address;

        if (!ModelState.IsValid)
        {
            await FillWaitSecondsAsync(address);
            return View(model);
        }

        var check = await _otp.CheckCodeAsync(address, model.Code);
        if (check.Otp == null)
        {
            ModelState.AddModelError(nameof(model.Code), check.Error ?? "Incorrect code.");
            await FillWaitSecondsAsync(address);
            return View(model);
        }

        var student = await _db.Users.FirstOrDefaultAsync(u => u.Email == address && u.Role == UserRole.Student && !u.IsDeleted);
        if (student == null)
        {
            TempData["Error"] = "This webmail is not in the student records. Ask the department admin.";
            return RedirectToAction(nameof(SignUp));
        }

        // The code was correct: the student's record (name, ID number) now becomes their real account
        student.PasswordHash = check.Otp.PendingPasswordHash;
        student.IsEmailVerified = true;
        student.MustChangePassword = false;   // they chose this password themselves
        student.FailedLoginCount = 0;
        student.LockoutEnd = null;
        await _db.SaveChangesAsync();

        await _otp.RemoveAsync(check.Otp);   // the code works only once
        return RedirectToAction(nameof(Verified));
    }

    [HttpGet]
    public IActionResult Verified() => View();

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ResendCode(string? email)
    {
        var address = (email ?? "").Trim().ToLowerInvariant();
        var student = await _db.Users.FirstOrDefaultAsync(u => u.Email == address && u.Role == UserRole.Student && !u.IsDeleted && !u.IsEmailVerified);
        if (student == null)
        {
            TempData["Error"] = "Please sign up again to get a new code.";
            return RedirectToAction(nameof(SignUp));
        }

        var result = await _otp.SendCodeAsync(address, student.FullName, null);
        if (result.Error != null)
        {
            TempData["Error"] = result.Error;
            return RedirectToAction(result.Error.StartsWith("Please sign up") ? nameof(SignUp) : nameof(VerifyEmail), new { email = address });
        }

        if (result.Sent)
            TempData["Info"] = _email.IsConfigured
                ? "A new code was sent. Check your webmail inbox."
                : "Development mode: the new code was printed in the terminal window that runs the app.";
        else
            TempData["Error"] = $"Please wait {result.WaitSeconds} seconds before asking for another code.";

        return RedirectToAction(nameof(VerifyEmail), new { email = address });
    }

    private async Task FillWaitSecondsAsync(string address)
    {
        var otp = await _otp.FindAsync(address);
        ViewBag.WaitSeconds = otp == null ? 0 : _otp.SecondsUntilResend(otp);
    }

    // ---------- Login (webmail + password, for students, faculty and admin) ----------
    [HttpGet]
    public IActionResult Login() => View(new LoginViewModel());

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(LoginViewModel model)
    {
        if (!ModelState.IsValid) return View(model);

        var email = model.Email.Trim().ToLowerInvariant();

        if (!EmailRules.IsValidLoginEmail(email))
        {
            ModelState.AddModelError(nameof(model.Email), $"Please enter a valid @{EmailRules.StudentDomain} webmail address");
            return View(model);
        }

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == email && !u.IsDeleted);
        if (user == null)
        {
            ModelState.AddModelError(nameof(model.Email), "No account found with this webmail");
            return View(model);
        }

        // A locked account cannot even try a password
        var now = DateTime.Now;
        if (user.LockoutEnd is DateTime until && until > now)
        {
            ModelState.AddModelError(nameof(model.Password),
                $"Too many failed attempts. This account is locked until {until:MMM d, h:mm tt}. Ask the department admin if you need help sooner.");
            return View(model);
        }

        // A student who has not entered the 6-digit code yet cannot log in
        if (!user.IsEmailVerified)
        {
            ViewBag.UnverifiedEmail = email;
            return View(model);
        }

        if (!PasswordHelper.Verify(user.PasswordHash, model.Password))
        {
            user.FailedLoginCount++;
            if (user.FailedLoginCount >= MaxFailedAttempts)
            {
                user.LockoutEnd = now.Add(LockoutDuration);
                user.FailedLoginCount = 0;
                await _db.SaveChangesAsync();
                ModelState.AddModelError(nameof(model.Password),
                    $"Too many failed attempts. This account is locked until {user.LockoutEnd:MMM d, h:mm tt}. Ask the department admin if you need help sooner.");
                return View(model);
            }

            await _db.SaveChangesAsync();
            var left = MaxFailedAttempts - user.FailedLoginCount;
            ModelState.AddModelError(nameof(model.Password),
                $"Incorrect webmail or password. Please try again. You have {left} attempt{(left == 1 ? "" : "s")} remaining.");
            return View(model);
        }

        // Correct password: clear the failed-attempt counter
        if (user.FailedLoginCount != 0 || user.LockoutEnd != null)
        {
            user.FailedLoginCount = 0;
            user.LockoutEnd = null;
            await _db.SaveChangesAsync();
        }

        await SignInUser(user);

        if (user.MustChangePassword)
            return RedirectToAction(nameof(ChangePassword));

        // Home sends each role to its own page (students go to the V2 dashboard)
        return RedirectToAction("Index", "Home");
    }

    // ---------- Forgot password: verify the webmail with a 6-digit code, then choose a new password ----------
    [HttpGet]
    public IActionResult ForgotPassword() => View(new ForgotPasswordViewModel());

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordViewModel model)
    {
        if (!ModelState.IsValid) return View(model);

        // The email must belong to an existing account before a code is sent
        var address = model.Email.Trim().ToLowerInvariant();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == address && !u.IsDeleted);
        if (user == null)
        {
            ModelState.AddModelError(nameof(model.Email), "No account uses this webmail. Check the spelling, or sign up first.");
            return View(model);
        }

        // A student who never finished Sign Up must verify first, otherwise a reset would skip the 6-digit code
        if (!user.IsEmailVerified)
        {
            ModelState.AddModelError(nameof(model.Email), "This webmail is not verified yet. Finish Sign Up and enter the 6-digit code first.");
            return View(model);
        }

        if (!_email.IsConfigured && !_env.IsDevelopment())
        {
            ModelState.AddModelError(nameof(model.Email), "Email sending is not set up on this server yet. Ask the department admin to reset your password.");
            return View(model);
        }

        // The same OTP service used by Sign Up checks that the person owns the webmail
        var result = await _otp.SendResetCodeAsync(address, user.FullName);
        if (result.Error != null)
        {
            ModelState.AddModelError(nameof(model.Email), result.Error);
            return View(model);
        }

        TempData["Info"] = result.Sent
            ? (_email.IsConfigured
                ? "We sent a 6-digit verification code to your webmail."
                : "Development mode: the verification code was printed in the terminal window that runs the app.")
            : $"A code was already sent. You can ask for a new one in {result.WaitSeconds} seconds.";

        return RedirectToAction(nameof(VerifyReset), new { email = address });
    }

    // Step 2: enter the 6-digit code before the new-password form is shown
    [HttpGet]
    public async Task<IActionResult> VerifyReset(string? email)
    {
        var address = (email ?? "").Trim().ToLowerInvariant();
        var otp = string.IsNullOrEmpty(address) ? null : await _otp.FindAsync(address);
        if (otp == null)
        {
            TempData["Error"] = "Request a verification code first.";
            return RedirectToAction(nameof(ForgotPassword));
        }

        ViewBag.WaitSeconds = _otp.SecondsUntilResend(otp);
        return View(new VerifyOtpViewModel { Email = address });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> VerifyReset(VerifyOtpViewModel model)
    {
        var address = model.Email.Trim().ToLowerInvariant();
        model.Email = address;

        if (!ModelState.IsValid)
        {
            await FillWaitSecondsAsync(address);
            return View(model);
        }

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == address && !u.IsDeleted && u.IsEmailVerified);
        if (user == null)
        {
            TempData["Error"] = "This webmail has no verified account. Start again with Forgot Password.";
            return RedirectToAction(nameof(ForgotPassword));
        }

        var check = await _otp.CheckCodeAsync(address, model.Code);
        if (check.Otp == null)
        {
            ModelState.AddModelError(nameof(model.Code), check.Error ?? "Incorrect code.");
            await FillWaitSecondsAsync(address);
            return View(model);
        }

        // The code is correct: issue a short-lived one-time reset token; the password is not changed yet
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        user.PasswordResetTokenHash = HashToken(token);
        user.PasswordResetExpires = DateTime.Now.AddMinutes(ResetLinkMinutes);
        await _db.SaveChangesAsync();

        await _otp.RemoveAsync(check.Otp);   // the code works only once
        return RedirectToAction(nameof(ResetPassword), new { email = address, token });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ResendResetCode(string? email)
    {
        var address = (email ?? "").Trim().ToLowerInvariant();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == address && !u.IsDeleted && u.IsEmailVerified);
        if (user == null)
        {
            TempData["Error"] = "This webmail has no verified account. Start again with Forgot Password.";
            return RedirectToAction(nameof(ForgotPassword));
        }

        var result = await _otp.SendResetCodeAsync(address, user.FullName);
        if (result.Error != null)
        {
            TempData["Error"] = result.Error;
            return RedirectToAction(result.Error.StartsWith("Please sign up") ? nameof(ForgotPassword) : nameof(VerifyReset), new { email = address });
        }

        if (result.Sent)
            TempData["Info"] = _email.IsConfigured
                ? "A new code was sent. Check your webmail inbox."
                : "Development mode: the new code was printed in the terminal window that runs the app.";
        else
            TempData["Error"] = $"Please wait {result.WaitSeconds} seconds before asking for another code.";

        return RedirectToAction(nameof(VerifyReset), new { email = address });
    }

    [HttpGet]
    public async Task<IActionResult> ResetPassword(string? email, string? token)
    {
        if (await FindResetUserAsync(email, token) == null)
        {
            ViewBag.Invalid = true;
            return View(new ResetPasswordViewModel());
        }
        return View(new ResetPasswordViewModel { Email = email!, Token = token! });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetPassword(ResetPasswordViewModel model)
    {
        if (!ModelState.IsValid) return View(model);

        var user = await FindResetUserAsync(model.Email, model.Token);
        if (user == null)
        {
            ViewBag.Invalid = true;
            return View(new ResetPasswordViewModel());
        }

        user.PasswordHash = PasswordHelper.Hash(model.NewPassword);
        user.MustChangePassword = false;          // they chose this password themselves
        user.PasswordResetTokenHash = null;       // the token works only once
        user.PasswordResetExpires = null;
        user.FailedLoginCount = 0;                // a reset also lifts any lockout
        user.LockoutEnd = null;
        await _db.SaveChangesAsync();

        // A signed-in user keeps the current session; a visitor goes to Log In with the success message
        if (User.Identity?.IsAuthenticated == true)
        {
            TempData["Success"] = "Your password was updated. You are still signed in with this session.";
            return RedirectToAction("Index", "Home");
        }

        TempData["Success"] = "Your password was updated. Log in with your new password.";
        return RedirectToAction(nameof(Login));
    }

    // The account that owns a valid, unexpired reset link (or null)
    private async Task<User?> FindResetUserAsync(string? email, string? token)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(token)) return null;

        var address = email.Trim().ToLowerInvariant();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == address && !u.IsDeleted);
        if (user?.PasswordResetTokenHash == null || user.PasswordResetExpires == null
            || user.PasswordResetExpires < DateTime.Now)
            return null;

        var expected = Encoding.UTF8.GetBytes(user.PasswordResetTokenHash);
        var actual = Encoding.UTF8.GetBytes(HashToken(token));
        return CryptographicOperations.FixedTimeEquals(expected, actual) ? user : null;
    }

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    [Authorize, HttpGet]
    public IActionResult ChangePassword() => View(new ChangePasswordViewModel());

    [Authorize, HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangePassword(ChangePasswordViewModel model)
    {
        if (!ModelState.IsValid) return View(model);

        var user = await _db.Users.FindAsync(User.GetUserId());
        if (user == null) return NotFound();

        if (!PasswordHelper.Verify(user.PasswordHash, model.CurrentPassword))
        {
            ModelState.AddModelError(nameof(model.CurrentPassword), "Current password is incorrect.");
            return View(model);
        }

        if (model.CurrentPassword == model.NewPassword)
        {
            ModelState.AddModelError(nameof(model.NewPassword), "Choose a password different from the current one.");
            return View(model);
        }

        user.PasswordHash = PasswordHelper.Hash(model.NewPassword);
        user.MustChangePassword = false;
        await _db.SaveChangesAsync();

        await SignInUser(user);   // refresh the login cookie so the "must change" flag is gone
        TempData["Success"] = "Your password was changed.";
        return RedirectToAction("Index", "Home");
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToAction("Index", "Home");
    }

    public IActionResult Denied() => View();

    // Stores id, name, role (and the "must change password" flag) inside the login cookie
    private async Task SignInUser(User user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.FullName),
            new(ClaimTypes.Role, user.Role.ToString()),
            new("IdNumber", user.IdNumber),
            new("run", AppRun.Id)   // ties this login to the current run of the app
        };
        if (user.MustChangePassword)
            claims.Add(new Claim("MustChangePassword", "true"));

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
    }
}
