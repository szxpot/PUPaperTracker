using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PUPaperTracker.Data;
using PUPaperTracker.Helpers;
using PUPaperTracker.Models;
using PUPaperTracker.Services;

namespace PUPaperTracker.Controllers;

[Authorize(Roles = "Admin")]
public class AdminController : Controller
{
    private readonly AppDbContext _db;
    private readonly PdfTextService _pdf;
    private readonly ArchiveCache _cache;
    private readonly ArchiveService _archive;

    public AdminController(AppDbContext db, PdfTextService pdf, ArchiveCache cache, ArchiveService archive)
    {
        _db = db;
        _pdf = pdf;
        _cache = cache;
        _archive = archive;
    }

    public async Task<IActionResult> Index()
    {
        ViewBag.Students = await _db.Users.CountAsync(u => u.Role == UserRole.Student && !u.IsDeleted);
        ViewBag.Faculty = await _db.Users.CountAsync(u => u.Role == UserRole.Faculty && !u.IsDeleted);
        ViewBag.Archives = await _db.ArchivePapers.CountAsync(a => !a.IsDeleted);
        ViewBag.Proposals = await _db.Proposals.CountAsync(p => !p.IsDeleted);
        ViewBag.Limits = await _db.Settings.AsNoTracking().FirstAsync();
        return View();
    }

    // ---------- User accounts ----------
    public async Task<IActionResult> Users()
    {
        ViewBag.DeletedCount = await _db.Users.CountAsync(u => u.IsDeleted);
        return View(await _db.Users.AsNoTracking().Where(u => !u.IsDeleted)
            .OrderBy(u => u.Role).ThenBy(u => u.FullName).ToListAsync());
    }

    [HttpGet]
    public IActionResult CreateUser() => View(new CreateUserViewModel());

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateUser(CreateUserViewModel model)
    {
        var idNumber = IdNumberRules.Normalize(model.IdNumber);
        var email = model.Email.Trim().ToLowerInvariant();

        if (model.Role == UserRole.Student)
        {
            if (!IdNumberRules.IsValidStudent(idNumber))
                ModelState.AddModelError(nameof(model.IdNumber), "Student ID must look like 202609786MN0 (9 digits, 2 letters, 1 digit).");
            if (!EmailRules.IsValidStudent(email))
                ModelState.AddModelError(nameof(model.Email), $"Student accounts must use name@{EmailRules.StudentDomain}");
        }
        else
        {
            if (!IdNumberRules.IsValidStaff(idNumber))
                ModelState.AddModelError(nameof(model.IdNumber), "ID number must be 4-20 letters or digits with no spaces.");
            if (!EmailRules.IsValidStaff(email))
                ModelState.AddModelError(nameof(model.Email), $"Faculty and admin accounts must use name@{EmailRules.StaffDomain}");
        }

        if (await _db.Users.AnyAsync(u => u.IdNumber == idNumber))
            ModelState.AddModelError(nameof(model.IdNumber), "This ID number is already in use (check Deleted users too).");
        if (await _db.Users.AnyAsync(u => u.Email == email))
            ModelState.AddModelError(nameof(model.Email), "This email is already registered (check Deleted users too).");

        if (!ModelState.IsValid) return View(model);

        _db.Users.Add(new User
        {
            IdNumber = idNumber,
            // the name shown everywhere: first name, then the last name when there is one
            FullName = string.Join(" ", new[] { model.FirstName, model.LastName }
                .Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!.Trim())),
            Email = email,
            PasswordHash = PasswordHelper.Hash(model.Password),
            MustChangePassword = true,   // the user must choose their own password at first login
            Role = model.Role
        });
        await _db.SaveChangesAsync();
        return RedirectToAction(nameof(Users));
    }

    // Lifts a login lockout early
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> UnlockUser(int id)
    {
        var user = await _db.Users.FindAsync(id);
        if (user == null) return NotFound();

        user.FailedLoginCount = 0;
        user.LockoutEnd = null;
        await _db.SaveChangesAsync();

        TempData["Success"] = $"{user.FullName} can log in again.";
        return RedirectToAction(nameof(Users));
    }

    // Gives a user a new temporary password (they must change it at next login)
    [HttpGet]
    public async Task<IActionResult> ResetPassword(int id)
    {
        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id);
        if (user == null) return NotFound();

        ViewBag.UserName = $"{user.FullName} ({user.IdNumber})";
        return View(model: id);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetPassword(int id, string newPassword)
    {
        if (id == User.GetUserId())
        {
            TempData["Error"] = "Use Change password for your own account.";
            return RedirectToAction(nameof(Users));
        }

        var user = await _db.Users.FindAsync(id);
        if (user == null) return NotFound();

        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 6)
        {
            ModelState.AddModelError("", "The temporary password must be at least 6 characters.");
            ViewBag.UserName = $"{user.FullName} ({user.IdNumber})";
            return View(model: id);
        }

        user.PasswordHash = PasswordHelper.Hash(newPassword);
        user.MustChangePassword = true;
        user.FailedLoginCount = 0;      // a reset also lifts any lockout
        user.LockoutEnd = null;
        await _db.SaveChangesAsync();

        TempData["Success"] = $"Temporary password set for {user.FullName}. They must change it at next login.";
        return RedirectToAction(nameof(Users));
    }

    // "Delete" only moves the account to the Deleted users list, so it can be restored
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteUser(int id)
    {
        if (id == User.GetUserId())
        {
            TempData["Error"] = "You cannot delete your own account.";
            return RedirectToAction(nameof(Users));
        }

        var user = await _db.Users.FindAsync(id);
        if (user == null) return NotFound();

        user.IsDeleted = true;
        await _db.SaveChangesAsync();

        TempData["Success"] = $"{user.FullName} was moved to Deleted users. You can restore the account there.";
        return RedirectToAction(nameof(Users));
    }

    public async Task<IActionResult> DeletedUsers() =>
        View(await _db.Users.AsNoTracking().Where(u => u.IsDeleted).OrderBy(u => u.FullName).ToListAsync());

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RestoreUser(int id)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id && u.IsDeleted);
        if (user == null) return NotFound();

        user.IsDeleted = false;
        await _db.SaveChangesAsync();

        TempData["Success"] = $"{user.FullName} was restored with the same ID number and password.";
        return RedirectToAction(nameof(Users));
    }

    // Permanent removal: only possible from the Deleted users list, and it cannot be undone
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteUserPermanently(int id)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id && u.IsDeleted);
        if (user == null) return NotFound();

        // A panelist who still has proposals assigned cannot be removed for good
        if (user.Role == UserRole.Faculty && await _db.Proposals.AnyAsync(p => p.FacultyId == id))
        {
            TempData["Error"] = "This panelist still has proposals assigned (some may be in Deleted titles) and cannot be permanently removed.";
            return RedirectToAction(nameof(DeletedUsers));
        }

        // Approved titles are part of the repository, so their author cannot be removed for good
        if (await _db.Proposals.AnyAsync(p => p.Status == ProposalStatus.Approved && !p.IsDeleted
                && (p.StudentId == id || p.CoAuthors.Any(c => c.Id == id))))
        {
            TempData["Error"] = "This student is an author of approved titles in the repository and cannot be permanently removed.";
            return RedirectToAction(nameof(DeletedUsers));
        }

        // Take this user out of the co-author lists of other proposals first (the database does not do it)
        var coAuthored = await _db.Proposals.Include(p => p.CoAuthors)
            .Where(p => p.CoAuthors.Any(c => c.Id == id)).ToListAsync();
        foreach (var other in coAuthored) other.CoAuthors.RemoveAll(c => c.Id == id);

        // Remove the user's own proposals and their files
        var proposals = await _db.Proposals.Include(p => p.Matches).Include(p => p.CoAuthors)
            .Where(p => p.StudentId == id).ToListAsync();
        foreach (var p in proposals) _pdf.Delete(p.FileName);
        _db.Proposals.RemoveRange(proposals);

        _db.Users.Remove(user);
        await _db.SaveChangesAsync();
        return RedirectToAction(nameof(DeletedUsers));
    }

    // ---------- Historical archive ----------
    public async Task<IActionResult> Archives()
    {
        ViewBag.DeletedCount = await _db.ArchivePapers.CountAsync(a => a.IsDeleted);
        return View(await _db.ArchivePapers.AsNoTracking().Where(a => !a.IsDeleted)
            .OrderByDescending(a => a.Year).ThenBy(a => a.Title).ToListAsync());
    }

    // Deleted titles: restore them or remove them for good
    public async Task<IActionResult> DeletedArchives() =>
        View(await _db.ArchivePapers.AsNoTracking().Where(a => a.IsDeleted)
            .OrderBy(a => a.Title).ToListAsync());

    [HttpGet]
    public IActionResult AddArchive() => View(new ArchiveViewModel());

    [HttpPost, ValidateAntiForgeryToken, RequestSizeLimit(30_000_000)]
    public async Task<IActionResult> AddArchive(ArchiveViewModel model)
    {
        var fileError = _archive.ValidatePdf(model.PdfFile);
        if (fileError != null)
            ModelState.AddModelError(nameof(model.PdfFile), fileError);

        if (!ModelState.IsValid) return View(model);

        try
        {
            await _archive.AddPaperAsync(model.Title.Trim(), model.Authors.Trim(), model.Year,
                model.Abstract, model.PdfFile!);
        }
        catch (InvalidDataException ex)
        {
            ModelState.AddModelError(nameof(model.PdfFile), ex.Message);
            return View(model);
        }

        return RedirectToAction(nameof(Archives));
    }

    // "Delete" only moves the title to Deleted titles: it leaves the repository and the similarity checks.
    // An approved title is also the student's proposal, so the proposal is hidden from the student and the
    // adviser too. Everything comes back when the title is restored.
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteArchive(int id)
    {
        var paper = await _db.ArchivePapers.FirstOrDefaultAsync(a => a.Id == id && !a.IsDeleted);
        if (paper == null) return NotFound();

        paper.IsDeleted = true;
        await SetProposalDeletedAsync(paper, true);
        await _db.SaveChangesAsync();
        _cache.Invalidate();

        TempData["Success"] = $"\"{paper.Title}\" was moved to Deleted titles. You can restore it there.";
        return RedirectToAction(nameof(Archives));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RestoreArchive(int id)
    {
        var paper = await _db.ArchivePapers.FirstOrDefaultAsync(a => a.Id == id && a.IsDeleted);
        if (paper == null) return NotFound();

        paper.IsDeleted = false;
        await SetProposalDeletedAsync(paper, false);
        await _db.SaveChangesAsync();
        _cache.Invalidate();

        TempData["Success"] = $"\"{paper.Title}\" was restored to the historical archive.";
        return RedirectToAction(nameof(Archives));
    }

    // Permanent removal: only possible from the Deleted titles list, and it cannot be undone.
    // For an approved title the student's proposal is deleted for good as well.
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteArchivePermanently(int id)
    {
        var paper = await _db.ArchivePapers.FirstOrDefaultAsync(a => a.Id == id && a.IsDeleted);
        if (paper == null) return NotFound();

        var hadProposal = false;
        if (paper.ProposalId != null)
        {
            var proposal = await _db.Proposals.Include(p => p.Matches).Include(p => p.CoAuthors)
                .FirstOrDefaultAsync(p => p.Id == paper.ProposalId);
            if (proposal != null)
            {
                _db.Proposals.Remove(proposal);   // its closest-paper rows and co-author links go with it
                hadProposal = true;
            }
        }

        _db.ArchivePapers.Remove(paper);
        await _db.SaveChangesAsync();
        _pdf.Delete(paper.FileName);   // the PDF belonged to the archive entry and the proposal, and both are gone
        _cache.Invalidate();

        TempData["Success"] = hadProposal
            ? $"\"{paper.Title}\" and the student's proposal were permanently deleted."
            : $"\"{paper.Title}\" was permanently deleted.";
        return RedirectToAction(nameof(DeletedArchives));
    }

    // An approved title and the student's proposal are the same paper: hide or show them together
    private async Task SetProposalDeletedAsync(ArchivePaper paper, bool deleted)
    {
        if (paper.ProposalId == null) return;

        var proposal = await _db.Proposals.FirstOrDefaultAsync(p => p.Id == paper.ProposalId);
        if (proposal != null) proposal.IsDeleted = deleted;
    }

    // ---------- Maximum allowed similarity (title, abstract, full manuscript) ----------
    [HttpGet]
    public async Task<IActionResult> Settings()
    {
        var limits = await _db.Settings.AsNoTracking().FirstAsync();
        return View(new ThresholdsViewModel
        {
            TitleThreshold = limits.TitleThreshold,
            AbstractThreshold = limits.AbstractThreshold,
            PdfThreshold = limits.PdfThreshold
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Settings(ThresholdsViewModel model)
    {
        if (!ModelState.IsValid) return View(model);

        var limits = await _db.Settings.FirstAsync();
        limits.TitleThreshold = model.TitleThreshold;
        limits.AbstractThreshold = model.AbstractThreshold;
        limits.PdfThreshold = model.PdfThreshold;
        await _db.SaveChangesAsync();

        TempData["Success"] = "The maximum allowed similarity was saved.";
        return RedirectToAction(nameof(Index));
    }
}
