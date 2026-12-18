using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PUPaperTracker.Data;
using PUPaperTracker.Helpers;
using PUPaperTracker.Models;
using PUPaperTracker.Services;

namespace PUPaperTracker.Controllers;

// Uploads stay in wwwroot/uploads so existing save/replace/delete code keeps working, but they are
// no longer served by UseStaticFiles. Every document goes through this authorization check first.
[Authorize]
public class DocumentController : Controller
{
    private readonly AppDbContext _db;
    private readonly IWebHostEnvironment _env;
    private readonly RepositoryService _repo;
    private readonly ArchiveService _archive;

    public DocumentController(AppDbContext db, IWebHostEnvironment env, RepositoryService repo, ArchiveService archive)
    {
        _db = db;
        _env = env;
        _repo = repo;
        _archive = archive;
    }

    public async Task<IActionResult> Download(string? file)
    {
        var storedName = Path.GetFileName(file ?? "");
        if (string.IsNullOrWhiteSpace(storedName) || storedName != file
            || storedName.Contains('/') || storedName.Contains('\\'))
            return NotFound();

        var allowed = await IsAllowedAsync(storedName);
        if (!allowed) return Forbid();

        var path = Path.Combine(_env.WebRootPath, "uploads", storedName);
        if (!System.IO.File.Exists(path)) return NotFound();

        var contentType = storedName.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)
            ? "application/vnd.openxmlformats-officedocument.wordprocessingml.document"
            : "application/pdf";
        return PhysicalFile(path, contentType, enableRangeProcessing: true);
    }

    // Public guests may view only finished archive papers (not approved proposals, not deleted records).
    [AllowAnonymous, HttpGet]
    public Task<IActionResult> ViewPublic(int id) => ServeRepositoryPdfAsync(id, asDownload: false, publicOnly: true);

    // Public guests may download the same eligible finished archive papers with a readable filename.
    [AllowAnonymous, HttpGet]
    public Task<IActionResult> DownloadPublic(int id) => ServeRepositoryPdfAsync(id, asDownload: true, publicOnly: true);

    // Signed-in students use the same repository papers and PDF responses.
    [HttpGet]
    public Task<IActionResult> ViewRepository(int id) => ServeRepositoryPdfAsync(id, asDownload: false, publicOnly: false);

    [HttpGet]
    public Task<IActionResult> DownloadRepository(int id) => ServeRepositoryPdfAsync(id, asDownload: true, publicOnly: false);

    private async Task<IActionResult> ServeRepositoryPdfAsync(int id, bool asDownload, bool publicOnly)
    {
        var paper = await _repo.FindRepositoryPaperAsync(id);
        if (paper == null)
            return RepositoryUnavailable(publicOnly
                ? "This paper is not available for public viewing."
                : "This paper is not available in the repository.");

        var path = _archive.ResolvePublicPdfPath(paper);
        if (path == null)
            return RepositoryUnavailable("The PDF for this paper is missing or unavailable.");

        try
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            const string contentType = "application/pdf";
            return asDownload
                ? File(stream, contentType, _archive.BuildPdfDownloadName(paper), enableRangeProcessing: true)
                : File(stream, contentType, enableRangeProcessing: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return RepositoryUnavailable("The PDF could not be opened. Try again later.",
                StatusCodes.Status503ServiceUnavailable);
        }
    }

    private IActionResult RepositoryUnavailable(string message, int statusCode = StatusCodes.Status404NotFound)
    {
        Response.StatusCode = statusCode;
        return View("PaperUnavailable", message);
    }

    private async Task<bool> IsAllowedAsync(string storedName)
    {
        var userId = User.GetUserId();
        var isAdmin = User.IsInRole(nameof(UserRole.Admin));
        var isFaculty = User.IsInRole(nameof(UserRole.Faculty));
        var isStudent = User.IsInRole(nameof(UserRole.Student));

        if (await _db.ArchivePapers.AsNoTracking()
            .AnyAsync(a => !a.IsDeleted && a.FileName == storedName))
            return true;   // repository archive papers are available to signed-in users

        var proposal = await _db.Proposals.AsNoTracking()
            .Include(p => p.CoAuthors)
            .FirstOrDefaultAsync(p => !p.IsDeleted && p.FileName == storedName);
        if (proposal == null) return false;

        if (isAdmin) return true;
        if (isFaculty)
            return proposal.FacultyId == userId && proposal.AdviserStatus != RequestStatus.Rejected;
        if (isStudent)
            return proposal.StudentId == userId
                || proposal.CoAuthors.Any(c => c.Id == userId)
                || proposal.Status == ProposalStatus.Approved;   // approved titles also live in the repository
        return false;
    }
}
