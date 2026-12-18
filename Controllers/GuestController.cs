using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PUPaperTracker.Models;
using PUPaperTracker.Services;

namespace PUPaperTracker.Controllers;

// Guest mode: anyone can browse the capstone repository and open public finished papers without an account.
// [AllowAnonymous] is explicit here, and nothing else in the app is reachable from this controller.
[AllowAnonymous]
public class GuestController : Controller
{
    private readonly RepositoryService _repo;
    private readonly ArchiveService _archive;

    public GuestController(RepositoryService repo, ArchiveService archive)
    {
        _repo = repo;
        _archive = archive;
    }

    public async Task<IActionResult> Index(string? q, string? source, int? yearFrom, int? yearTo)
    {
        var sourceValue = source?.ToLowerInvariant();
        var page = new RepositoryPageViewModel
        {
            Query = q,
            Source = sourceValue == "archive" ? "archive" : "all",
            YearFrom = yearFrom is >= 1900 and <= 2100 ? yearFrom : null,
            YearTo = yearTo is >= 1900 and <= 2100 ? yearTo : null,
            IsGuest = true
        };
        return View(await _repo.SearchPageAsync(page));
    }

    // Details for a public finished paper. Approved proposals (ProposalId != null) stay private.
    [HttpGet]
    public async Task<IActionResult> Details(int id)
    {
        var paper = await _repo.FindRepositoryPaperAsync(id);
        if (paper == null)
        {
            Response.StatusCode = StatusCodes.Status404NotFound;
            return View("PaperUnavailable", "This paper is not available for public viewing.");
        }

        return View(new PaperDetailsViewModel
        {
            Paper = paper,
            HasStoredFile = !string.IsNullOrWhiteSpace(paper.FileName),
            CanOpenPdf = _archive.ResolvePublicPdfPath(paper) != null,
            BackController = "Guest",
            BackAction = nameof(Index),
            ViewPdfAction = nameof(DocumentController.ViewPublic),
            DownloadPdfAction = nameof(DocumentController.DownloadPublic)
        });
    }
}
