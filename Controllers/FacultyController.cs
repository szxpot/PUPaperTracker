using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PUPaperTracker.Data;
using PUPaperTracker.Helpers;
using PUPaperTracker.Models;
using PUPaperTracker.Services;

namespace PUPaperTracker.Controllers;

[Authorize(Roles = "Faculty")]
public class FacultyController : Controller
{
    private readonly AppDbContext _db;
    private readonly RepositoryService _repo;
    private readonly SimilarityService _sim;
    private readonly ArchiveCache _cache;

    public FacultyController(AppDbContext db, RepositoryService repo, SimilarityService sim, ArchiveCache cache)
    {
        _db = db;
        _repo = repo;
        _sim = sim;
        _cache = cache;
    }

    // Faculty dashboard: the proposals students sent to ME (passed or flagged for manual examination)
    public async Task<IActionResult> Index()
    {
        var me = User.GetUserId();
        var proposals = await _db.Proposals.Include(p => p.Student).Include(p => p.CoAuthors)
            .Where(p => p.FacultyId == me && !p.IsDeleted)
            .OrderBy(p => p.AdviserStatus)              // pending first
            .ThenByDescending(p => p.SubmittedAt).ToListAsync();
        return View(proposals);
    }

    // Open one proposal sent to me
    [HttpGet]
    public async Task<IActionResult> Review(int id)
    {
        var proposal = await FindAssignedProposalAsync(id);
        if (proposal == null) return NotFound();

        ViewBag.Limits = await _sim.GetLimitsAsync();
        return View(proposal);
    }

    // Accept or reject the advisership for this proposal
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Respond(int id, bool accept)
    {
        var proposal = await FindAssignedProposalAsync(id);
        if (proposal == null || proposal.AdviserStatus != RequestStatus.Pending) return NotFound();

        proposal.AdviserStatus = accept ? RequestStatus.Accepted : RequestStatus.Rejected;
        await AddProposalNotificationsAsync(proposal,
            accept ? "Your adviser accepted the review request." : "Your adviser declined the review request.", null);
        await _db.SaveChangesAsync();

        return accept ? RedirectToAction(nameof(Review), new { id }) : RedirectToAction(nameof(Index));
    }

    // Approve or request a revision (only after accepting the advisership)
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Review(int id, string decision, string? comment, string? finding)
    {
        var proposal = await FindAssignedProposalAsync(id);
        if (proposal == null) return NotFound();
        if (decision is not ("approve" or "revise")) return BadRequest();
        if (proposal.AdviserStatus != RequestStatus.Accepted) return BadRequest();
        if (proposal.Status == ProposalStatus.Approved) return BadRequest();   // approved titles are final

        var previousStatus = proposal.Status;
        var previousComment = proposal.FacultyComment;
        var previousFinding = proposal.ExaminationFinding;

        // A flagged proposal must be examined manually first: the adviser records what the similarities are
        if (proposal.IsFlagged)
        {
            if (finding == null || !ExaminationFindings.All.Contains(finding))
            {
                TempData["Error"] = "Choose the finding of your manual examination first.";
                return RedirectToAction(nameof(Review), new { id });
            }
            if (decision == "approve" && finding == ExaminationFindings.Copied)
            {
                TempData["Error"] = "A proposal with substantial copied content cannot be approved. Request a revision instead.";
                return RedirectToAction(nameof(Review), new { id });
            }
            proposal.ExaminationFinding = finding;
        }
        else
        {
            proposal.ExaminationFinding = null;
        }

        proposal.Status = decision == "approve" ? ProposalStatus.Approved : ProposalStatus.RevisionRequested;
        proposal.FacultyComment = comment;

        if (proposal.Status != previousStatus
            || !string.Equals(proposal.FacultyComment, previousComment, StringComparison.Ordinal)
            || !string.Equals(proposal.ExaminationFinding, previousFinding, StringComparison.Ordinal))
        {
            var update = proposal.Status == ProposalStatus.Approved
                ? "Your adviser approved the proposal."
                : "Your adviser requested a revision.";
            await AddProposalNotificationsAsync(proposal, update, proposal.FacultyComment);
        }

        // An approved title joins the historical archive: it appears in the repository
        // and is used in every future similarity check.
        if (proposal.Status == ProposalStatus.Approved)
        {
            _db.ArchivePapers.Add(new ArchivePaper
            {
                Title = proposal.Title,
                Authors = string.Join(", ", proposal.GetAuthors().Select(a => a.FullName)),
                Year = DateTime.Now.Year,
                Abstract = proposal.Abstract,
                FileName = proposal.FileName,
                ExtractedText = proposal.ExtractedText,
                ProposalId = proposal.Id
            });
        }

        await _db.SaveChangesAsync();
        if (proposal.Status == ProposalStatus.Approved) _cache.Invalidate();   // the archive has a new paper
        return RedirectToAction(nameof(Index));
    }

    // Capstone repository (historical archive), same as the student side
    public async Task<IActionResult> Repository(string? q)
    {
        ViewBag.Query = q;
        return View(await _repo.SearchAsync(q));
    }

    // Title uniqueness check, same as the student side
    [HttpGet]
    public IActionResult TitleCheck() => View(new TitleCheckViewModel());

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> TitleCheck(TitleCheckViewModel model)
    {
        if (!ModelState.IsValid) return View(model);

        model.Matches = await _sim.CheckTitleAsync(model.Title);
        model.Threshold = (await _sim.GetLimitsAsync()).TitleThreshold;
        return View(model);
    }

    // A panelist can only open proposals that were sent to them and that they did not reject
    private async Task<Proposal?> FindAssignedProposalAsync(int proposalId)
    {
        var me = User.GetUserId();
        return await _db.Proposals.Include(p => p.Student).Include(p => p.CoAuthors).Include(p => p.Matches)
            .FirstOrDefaultAsync(p => p.Id == proposalId
                && p.FacultyId == me
                && !p.IsDeleted
                && p.AdviserStatus != RequestStatus.Rejected);
    }

    private async Task AddProposalNotificationsAsync(Proposal proposal, string update, string? remarks)
    {
        var recipientIds = proposal.CoAuthors.Select(author => author.Id)
            .Append(proposal.StudentId)
            .Distinct()
            .ToList();

        var adviserName = User.Identity?.Name ?? "Your adviser";
        var now = DateTime.Now;
        _db.ProposalNotifications.AddRange(recipientIds.Select(recipientId => new ProposalNotification
        {
            RecipientUserId = recipientId,
            ProposalId = proposal.Id,
            ProposalTitle = proposal.Title,
            AdviserName = adviserName,
            UpdateText = update,
            Remarks = string.IsNullOrWhiteSpace(remarks) ? null : remarks.Trim(),
            CreatedAt = now,
            IsRead = false
        }));
        await Task.CompletedTask;
    }
}
