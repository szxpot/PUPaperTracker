using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PUPaperTracker.Data;
using PUPaperTracker.Helpers;
using PUPaperTracker.Models;
using PUPaperTracker.Services;

namespace PUPaperTracker.Controllers;

[Authorize(Roles = "Student")]
public class StudentController : Controller
{
    private const long MaxFileSize = 20 * 1024 * 1024; // 20 MB
    private const int MaxCoAuthors = 4;
    private const int MaxGroupProposals = 3;
    private const int RequiredRejections = 3;

    private readonly AppDbContext _db;
    private readonly PdfTextService _pdf;
    private readonly SimilarityService _sim;
    private readonly RepositoryService _repo;
    private readonly ArchiveCache _cache;
    private readonly ArchiveService _archive;
    private readonly ILogger<StudentController> _logger;

    public StudentController(AppDbContext db, PdfTextService pdf, SimilarityService sim, RepositoryService repo,
        ArchiveCache cache, ArchiveService archive, ILogger<StudentController> logger)
    {
        _db = db;
        _pdf = pdf;
        _sim = sim;
        _repo = repo;
        _cache = cache;
        _archive = archive;
        _logger = logger;
    }

    // Student portal home: proposals I wrote or co-wrote
    public async Task<IActionResult> Index()
    {
        var id = User.GetUserId();
        var proposals = await _db.Proposals
            .Include(p => p.Faculty).Include(p => p.Student).Include(p => p.CoAuthors)
            .Where(p => !p.IsDeleted && (p.StudentId == id || p.CoAuthors.Any(c => c.Id == id)))
            .OrderByDescending(p => p.SubmittedAt).ToListAsync();
        var groups = proposals.GroupBy(p => GroupSignature(p.GetAuthors())).ToList();
        var editableIds = new HashSet<int>();
        ViewBag.ProposalGroups = groups
            .Select(group =>
            {
                var groupProposals = group.ToList();
                var members = groupProposals.First().GetAuthors().OrderBy(a => a.FullName).ToList();
                // Same capacity calculation as the Submit page and proposal details (one shared contract).
                var capacity = CapacityFor(groupProposals);
                foreach (var proposal in groupProposals.Where(p => !capacity.HasApproved && p.StudentId == id
                    && (p.Status == ProposalStatus.RevisionRequested
                        || (capacity.CanResubmit && IsAdviserRejection(p)))))
                    editableIds.Add(proposal.Id);
                return new StudentProposalGroupViewModel
                {
                    Members = members,
                    ProposalCount = groupProposals.Count,
                    CoAuthorIds = string.Join(", ", members.Where(a => a.Id != id).Select(a => a.IdNumber)),
                    AllRejected = capacity.AllRejected,
                    CanResubmit = capacity.CanResubmit,
                    HasApproved = capacity.HasApproved,
                    RejectionCount = capacity.RejectionCount,
                    Capacity = capacity,
                    Proposals = groupProposals.OrderByDescending(p => p.SubmittedAt).ToList()
                };
            })
            .OrderBy(group => group.Members.FirstOrDefault()?.FullName)
            .ToList();
        ViewBag.EditableProposalIds = editableIds;
        return View(proposals);
    }

    // The standalone checker reads the archive and returns its result without saving a proposal.
    [HttpGet]
    public IActionResult Checker() => View();

    [HttpPost, ValidateAntiForgeryToken, RequestSizeLimit(22_020_096), RequestFormLimits(MultipartBodyLengthLimit = 22_020_096)]
    public async Task<IActionResult> CheckPaper([FromForm] PaperCheckerRequest model)
    {
        if (string.IsNullOrWhiteSpace(model.Title))
            return BadRequest(new { message = "Enter a paper title." });
        if (model.Title.Trim().Length > 250)
            return BadRequest(new { message = "The title must be 250 characters or fewer." });
        if (string.IsNullOrWhiteSpace(model.Abstract))
            return BadRequest(new { message = "Enter your research abstract." });
        if (model.Document == null || model.Document.Length == 0)
            return BadRequest(new { message = "Upload a PDF or DOCX file before checking." });
        if (model.Document.Length > MaxFileSize)
            return BadRequest(new { message = "The file is larger than 20 MB." });

        if (!IsAllowedDocument(model.Document, out var formatError))
            return BadRequest(new { message = formatError });

        try
        {
            var text = await _pdf.ExtractForCheckAsync(model.Document);
            var result = await _sim.CheckPaperAsync(model.Title.Trim(), model.Abstract, text);
            var limits = await _sim.GetLimitsAsync();

            return Json(new PaperCheckerResultViewModel
            {
                TitlePercent = result.TitlePercent,
                AbstractPercent = result.AbstractPercent,
                PdfPercent = result.PdfPercent,
                TitleThreshold = limits.TitleThreshold,
                AbstractThreshold = limits.AbstractThreshold,
                PdfThreshold = limits.PdfThreshold,
                TitleFlagged = result.TitleFlagged,
                AbstractFlagged = result.AbstractFlagged,
                PdfFlagged = result.PdfFlagged,
                Matches = result.Matches.Select(match => new PaperMatchViewModel
                {
                    Title = match.MatchedTitle,
                    TitlePercent = match.TitlePercent,
                    AbstractPercent = match.AbstractPercent,
                    PdfPercent = match.PdfPercent
                }).ToList()
            });
        }
        catch (InvalidDataException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (Exception ex)
        {
            // Never let an unexpected PDF/DOCX parser failure take the request down without a response.
            _logger.LogError(ex, "Paper check failed for a student upload.");
            return StatusCode(500, new { message = "The file could not be checked. Make sure it is a valid PDF or DOCX, then try again." });
        }
    }

    // ---------- Submit a new proposal (and choose the adviser / panelist) ----------
    [HttpGet]
    public async Task<IActionResult> Submit(string? title, string? abstractText, string? coAuthorIds)
    {
        await LoadFacultyAsync();
        var studentId = User.GetUserId();
        var myIdNumber = await _db.Users.Where(u => u.Id == studentId).Select(u => u.IdNumber).FirstAsync();
        var (coAuthors, error) = await FindCoAuthorsAsync(coAuthorIds, myIdNumber);
        var model = new SubmitProposalViewModel
        {
            Title = title ?? "",
            Abstract = abstractText,
            CoAuthorIds = string.Join(", ", coAuthors.Select(a => a.IdNumber)),
            SelectedMembers = ToSelectedMembers(coAuthors)
        };
        if (error != null) ModelState.AddModelError(nameof(model.CoAuthorIds), error);
        await SetGroupSubmissionCountAsync(model, coAuthors, studentId);
        return View(model);
    }

    // The group signature is the exact set of members, independent of the order they were entered.
    private static GroupCapacityViewModel CapacityFor(IReadOnlyCollection<Proposal> group)
    {
        var hasApproved = group.Any(p => p.Status == ProposalStatus.Approved);
        var rejectionCount = group.Count(IsAdviserRejection);
        return new GroupCapacityViewModel
        {
            Count = group.Count,
            RejectionCount = rejectionCount,
            HasApproved = hasApproved,
            // Only actual adviser rejections count. An approved or revision-requested proposal
            // is an unrelated status and must never help unlock resubmission.
            AllRejected = !hasApproved
                && group.Count >= MaxGroupProposals
                && rejectionCount >= RequiredRejections
                && rejectionCount == group.Count
        };
    }

    // A proposal is a rejection only when its adviser response is Rejected on a live attempt.
    // Approved and revision-requested proposals are separate workflow states, not rejections.
    private static bool IsAdviserRejection(Proposal proposal) =>
        proposal.AdviserStatus == RequestStatus.Rejected
        && proposal.Status is not (ProposalStatus.Approved or ProposalStatus.RevisionRequested);

    // Shared by the Submit GET and every failed POST path: one capacity contract for the V2 UI.
    private async Task SetGroupSubmissionCountAsync(SubmitProposalViewModel model,
        IReadOnlyCollection<User> coAuthors, int studentId)
    {
        var me = await _db.Users.AsNoTracking().FirstAsync(u => u.Id == studentId);
        model.Capacity = CapacityFor(await GroupProposalsAsync(new[] { me }.Concat(coAuthors)));
        ViewBag.Capacity = model.Capacity;
    }

    [HttpPost, ValidateAntiForgeryToken, RequestSizeLimit(30_000_000)]
    public async Task<IActionResult> Submit(SubmitProposalViewModel model)
    {
        ValidateDocument(model);
        if (!await FacultyExistsAsync(model.FacultyId))
            ModelState.AddModelError(nameof(model.FacultyId), "Please choose an adviser / panelist.");

        var studentId = User.GetUserId();
        var me = await _db.Users.AsNoTracking().FirstAsync(u => u.Id == studentId);
        var (coAuthors, coError) = await FindCoAuthorsAsync(model.CoAuthorIds, me.IdNumber);
        model.SelectedMembers = ToSelectedMembers(coAuthors);
        if (coError != null)
            ModelState.AddModelError(nameof(model.CoAuthorIds), coError);

        var group = await GroupProposalsAsync(new[] { me }.Concat(coAuthors));
        if (coError == null && CapacityFor(group).HasApproved)
            ModelState.AddModelError(nameof(model.CoAuthorIds),
                "Your group already has an approved proposal.");
        else if (coError == null && group.Count >= MaxGroupProposals)
            ModelState.AddModelError(nameof(model.CoAuthorIds),
                "This research group has reached the three-proposal limit.");

        if (!ModelState.IsValid)
        {
            await LoadFacultyAsync();
            model.Capacity = CapacityFor(group);
            ViewBag.Capacity = model.Capacity;
            return View(model);
        }

        string storedName, text;
        PaperCheckResult result;
        try
        {
            (storedName, text) = await _pdf.SaveAndExtractAsync(model.PdfFile!);
            result = await _sim.CheckPaperAsync(model.Title, model.Abstract, text);
        }
        catch (InvalidDataException ex)
        {
            ModelState.AddModelError(nameof(model.PdfFile), ex.Message);
            await LoadFacultyAsync();
            await SetGroupSubmissionCountAsync(model, coAuthors, studentId);
            return View(model);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Submit for Review failed while processing a document.");
            ModelState.AddModelError(nameof(model.PdfFile), "The document could not be checked. Try again or upload a different file.");
            await LoadFacultyAsync();
            await SetGroupSubmissionCountAsync(model, coAuthors, studentId);
            return View(model);
        }

        var title = model.Title.Trim();

        // Recalculate capacity from the database immediately before saving, so two tabs or a repeated
        // click cannot create a fourth proposal for the same group.
        var latestGroup = await GroupProposalsAsync(new[] { me }.Concat(coAuthors));
        if (CapacityFor(latestGroup).HasApproved || latestGroup.Count >= MaxGroupProposals)
        {
            _pdf.Delete(storedName);
            ModelState.AddModelError(nameof(model.CoAuthorIds),
                CapacityFor(latestGroup).HasApproved
                    ? "Your group already has an approved proposal."
                    : "This research group has reached the three-proposal limit.");
            await LoadFacultyAsync();
            model.Capacity = CapacityFor(latestGroup);
            ViewBag.Capacity = model.Capacity;
            return View(model);
        }

        // Repeated clicks for the same proposal are ignored instead of saving a duplicate.
        if (latestGroup.Any(p => p.StudentId == studentId
                && string.Equals(p.Title, title, StringComparison.OrdinalIgnoreCase)
                && (DateTime.Now - p.SubmittedAt).TotalSeconds < 20))
        {
            _pdf.Delete(storedName);
            TempData["Info"] = "This proposal was already submitted.";
            return RedirectToAction(nameof(Index));
        }

        var proposal = new Proposal
        {
            Title = title,
            Abstract = model.Abstract,
            FileName = storedName,
            ExtractedText = text,
            StudentId = studentId,
            CoAuthors = coAuthors,
            FacultyId = model.FacultyId,
            AdviserStatus = RequestStatus.Pending,
            TitlePercent = result.TitlePercent,
            AbstractPercent = result.AbstractPercent,
            PdfPercent = result.PdfPercent,
            FlagTitle = result.TitleFlagged,
            FlagAbstract = result.AbstractFlagged,
            FlagPdf = result.PdfFlagged,
            // A flagged proposal still goes to the adviser, who examines it manually
            Status = result.IsFlagged ? ProposalStatus.Flagged : ProposalStatus.Passed,
            SubmittedAt = DateTime.Now,
            Matches = result.Matches
        };
        _db.Proposals.Add(proposal);
        await _db.SaveChangesAsync();

        TempData["ClearDraftKey"] = $"pupaper.submitDraft.{studentId}";   // the saved draft is no longer needed
        TempData["ClearReviewFileStudentId"] = studentId.ToString();
        TempData["Success"] = "Your proposal was submitted to your adviser.";
        return RedirectToAction(nameof(Index));
    }

    // ---------- Edit and resubmit (after a revision request or when the adviser declined) ----------
    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        var proposal = await LoadEditableAsync(id);
        if (proposal == null) return NotFound();

        var capacity = await PrepareEditAsync(proposal);
        return View("Submit", new SubmitProposalViewModel
        {
            Title = proposal.Title,
            Abstract = proposal.Abstract,
            CoAuthorIds = string.Join(", ", proposal.CoAuthors.Select(c => c.IdNumber)),
            FacultyId = proposal.FacultyId,
            SelectedMembers = ToSelectedMembers(proposal.CoAuthors),
            Capacity = capacity
        });
    }

    [HttpPost, ValidateAntiForgeryToken, RequestSizeLimit(30_000_000)]
    public async Task<IActionResult> Edit(int id, SubmitProposalViewModel model)
    {
        var proposal = await LoadEditableAsync(id);
        if (proposal == null) return NotFound();

        // An adviser who already accepted stays; otherwise the student may choose again
        var adviserLocked = proposal.AdviserStatus == RequestStatus.Accepted;

        ValidateDocument(model);
        if (!adviserLocked && !await FacultyExistsAsync(model.FacultyId))
            ModelState.AddModelError(nameof(model.FacultyId), "Please choose an adviser / panelist.");

        var (coAuthors, coError) = await FindCoAuthorsAsync(model.CoAuthorIds, proposal.Student!.IdNumber);
        model.SelectedMembers = ToSelectedMembers(coAuthors);
        if (coError != null)
            ModelState.AddModelError(nameof(model.CoAuthorIds), coError);

        // Moving a proposal into another group must not push that group past the three-proposal limit.
        if (coError == null)
        {
            var newMembers = new[] { proposal.Student! }.Concat(coAuthors).ToList();
            if (GroupSignature(newMembers) != GroupSignature(proposal.GetAuthors()))
            {
                var newGroup = await GroupProposalsAsync(newMembers);
                if (newGroup.Count >= MaxGroupProposals)
                    ModelState.AddModelError(nameof(model.CoAuthorIds),
                        "This research group has reached the three-proposal limit.");
            }
        }

        if (!ModelState.IsValid)
        {
            model.Capacity = await PrepareEditAsync(proposal);
            return View("Submit", model);
        }

        string storedName, text;
        PaperCheckResult result;
        try
        {
            (storedName, text) = await _pdf.SaveAndExtractAsync(model.PdfFile!);
            result = await _sim.CheckPaperAsync(model.Title, model.Abstract, text);
        }
        catch (InvalidDataException ex)
        {
            ModelState.AddModelError(nameof(model.PdfFile), ex.Message);
            model.Capacity = await PrepareEditAsync(proposal);
            return View("Submit", model);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Edit and resubmit failed while processing document {ProposalId}.", id);
            ModelState.AddModelError(nameof(model.PdfFile), "The document could not be checked. Try again or upload a different file.");
            model.Capacity = await PrepareEditAsync(proposal);
            return View("Submit", model);
        }

        // Recheck the limit immediately before saving when the member set changed.
        var latestMembers = new[] { proposal.Student! }.Concat(coAuthors).ToList();
        if (GroupSignature(latestMembers) != GroupSignature(proposal.GetAuthors()))
        {
            var latestGroup = await GroupProposalsAsync(latestMembers);
            if (latestGroup.Count >= MaxGroupProposals)
            {
                _pdf.Delete(storedName);
                ModelState.AddModelError(nameof(model.CoAuthorIds),
                    "This research group has reached the three-proposal limit.");
                model.Capacity = await PrepareEditAsync(proposal);
                return View("Submit", model);
            }
        }

        var oldFile = proposal.FileName;
        proposal.Title = model.Title.Trim();
        proposal.Abstract = model.Abstract;
        proposal.FileName = storedName;
        proposal.ExtractedText = text;
        proposal.TitlePercent = result.TitlePercent;
        proposal.AbstractPercent = result.AbstractPercent;
        proposal.PdfPercent = result.PdfPercent;
        proposal.FlagTitle = result.TitleFlagged;
        proposal.FlagAbstract = result.AbstractFlagged;
        proposal.FlagPdf = result.PdfFlagged;
        proposal.ExaminationFinding = null;   // the new version gets a new examination
        proposal.SubmittedAt = DateTime.Now;
        proposal.Status = result.IsFlagged
            ? ProposalStatus.Flagged
            : adviserLocked ? ProposalStatus.Resubmitted : ProposalStatus.Passed;

        if (!adviserLocked)
        {
            proposal.FacultyId = model.FacultyId;
            proposal.AdviserStatus = RequestStatus.Pending;
        }

        proposal.CoAuthors.Clear();
        proposal.CoAuthors.AddRange(coAuthors);

        _db.SimilarityMatches.RemoveRange(proposal.Matches);
        proposal.Matches = result.Matches;

        await _db.SaveChangesAsync();
        _pdf.Delete(oldFile);   // the old version of the file is replaced

        TempData["ClearDraftKey"] = $"pupaper.editDraft.{proposal.StudentId}.{proposal.Id}";
        TempData["ClearReviewFileStudentId"] = proposal.StudentId.ToString();
        TempData["Success"] = "Your revised proposal was submitted to your adviser.";
        return RedirectToAction(nameof(Index));
    }

    // Shows the three similarity checks and the closest papers of one proposal
    public async Task<IActionResult> Result(int id)
    {
        var studentId = User.GetUserId();
        var proposal = await _db.Proposals
            .Include(p => p.Matches).Include(p => p.Faculty).Include(p => p.Student).Include(p => p.CoAuthors)
            .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted && (p.StudentId == studentId || p.CoAuthors.Any(c => c.Id == studentId)));
        if (proposal == null) return NotFound();

        var group = await GroupProposalsAsync(proposal.GetAuthors());
        var capacity = CapacityFor(group);
        ViewBag.CanEdit = !capacity.HasApproved
            && proposal.Status != ProposalStatus.Approved
            && proposal.StudentId == studentId
            && (proposal.Status == ProposalStatus.RevisionRequested
                || (capacity.CanResubmit && IsAdviserRejection(proposal)));
        ViewBag.Capacity = capacity;
        ViewBag.Limits = await _sim.GetLimitsAsync();
        return View(proposal);
    }

    // ---------- Delete a draft the student no longer needs ----------
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteDraft(int id)
    {
        var proposal = await LoadEditableAsync(id);   // main author only, and never an approved or under-review proposal
        if (proposal == null) return NotFound();

        var fileName = proposal.FileName;
        TempData["ClearDraftKey"] = $"pupaper.editDraft.{proposal.StudentId}.{proposal.Id}";

        _db.Proposals.Remove(proposal);   // its matches and co-author links go with it
        await _db.SaveChangesAsync();
        _pdf.Delete(fileName);

        TempData["Success"] = "The draft was deleted.";
        return RedirectToAction(nameof(Index));
    }

    // ---------- Title uniqueness check ----------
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

    // ---------- Suggestions while searching for proposal group members ----------
    [HttpGet]
    public async Task<IActionResult> FindStudents(string? term)
    {
        term = (term ?? "").Trim().ToUpperInvariant();
        if (term.Length < 2) return Json(new List<object>());

        var me = User.GetUserId();
        var students = await _db.Users.AsNoTracking()
            .Where(u => u.Role == UserRole.Student && !u.IsDeleted && u.Id != me
                && (u.IdNumber.Contains(term) || u.FullName.ToUpper().Contains(term)))
            .OrderBy(u => u.FullName).ThenBy(u => u.IdNumber).Take(8)
            .Select(u => new { u.IdNumber, u.FullName })
            .ToListAsync();
        return Json(students);
    }

    // ---------- Search the capstone repository (finished papers only) ----------
    public async Task<IActionResult> Repository(string? q, string? source, int? yearFrom, int? yearTo)
    {
        var page = new RepositoryPageViewModel
        {
            Query = q,
            Source = NormalizeSource(source),
            YearFrom = NormalizeYear(yearFrom),
            YearTo = NormalizeYear(yearTo),
            CanUploadFinishedPaper = true
        };
        return View(await _repo.SearchPageAsync(page));
    }

    // ---------- V2: repository paper details (same layout as Guest Mode) ----------
    [HttpGet]
    public async Task<IActionResult> Details(int id)
    {
        var paper = await _repo.FindRepositoryPaperAsync(id);
        if (paper == null)
        {
            Response.StatusCode = StatusCodes.Status404NotFound;
            return View("PaperUnavailable", "This paper is not available in the repository.");
        }

        return View(new PaperDetailsViewModel
        {
            Paper = paper,
            HasStoredFile = !string.IsNullOrWhiteSpace(paper.FileName),
            CanOpenPdf = _archive.ResolvePublicPdfPath(paper) != null,
            BackController = "Student",
            BackAction = nameof(Repository),
            ViewPdfAction = nameof(DocumentController.ViewRepository),
            DownloadPdfAction = nameof(DocumentController.DownloadRepository)
        });
    }

    // ---------- V2: upload a finished capstone paper to the public repository ----------
    [HttpGet]
    public async Task<IActionResult> UploadFinishedPaper()
    {
        var me = await _db.Users.AsNoTracking().FirstAsync(u => u.Id == User.GetUserId());
        return View(new ArchiveViewModel { Authors = me.FullName, Year = DateTime.Now.Year });
    }

    [HttpPost, ValidateAntiForgeryToken, RequestSizeLimit(30_000_000)]
    public async Task<IActionResult> UploadFinishedPaper(ArchiveViewModel model)
    {
        var fileError = _archive.ValidatePdf(model.PdfFile);
        if (fileError != null)
            ModelState.AddModelError(nameof(model.PdfFile), fileError);

        if (!ModelState.IsValid) return View(model);

        try
        {
            // ProposalId stays null: this is a finished paper, not a student proposal.
            await _archive.AddPaperAsync(model.Title.Trim(), model.Authors.Trim(), model.Year,
                model.Abstract, model.PdfFile!, proposalId: null);
        }
        catch (InvalidDataException ex)
        {
            ModelState.AddModelError(nameof(model.PdfFile), ex.Message);
            return View(model);
        }

        TempData["Success"] = $"\"{model.Title.Trim()}\" was added to the Capstone Repository.";
        return RedirectToAction(nameof(Repository));
    }

    // ---------- V2 student profile ----------
    public async Task<IActionResult> Profile()
    {
        var me = await _db.Users.AsNoTracking().FirstAsync(u => u.Id == User.GetUserId());
        return View(me);
    }

    // ---------- V2 proposal notifications (records created by faculty actions) ----------
    public async Task<IActionResult> Notifications()
    {
        var studentId = User.GetUserId();
        var notes = await _db.ProposalNotifications.AsNoTracking()
            .Where(n => n.RecipientUserId == studentId)
            .OrderByDescending(n => n.CreatedAt).ToListAsync();
        ViewBag.UnreadCount = notes.Count(n => !n.IsRead);
        return View(notes);
    }

    public async Task<IActionResult> NotificationDetails(int id)
    {
        var studentId = User.GetUserId();
        var note = await _db.ProposalNotifications.AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == id && n.RecipientUserId == studentId);
        if (note == null) return NotFound();
        return View(note);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkNotificationRead(int id, string? returnUrl)
    {
        var studentId = User.GetUserId();
        var note = await _db.ProposalNotifications
            .FirstOrDefaultAsync(n => n.Id == id && n.RecipientUserId == studentId);
        if (note == null) return NotFound();

        if (!note.IsRead)
        {
            note.IsRead = true;
            await _db.SaveChangesAsync();
        }
        return LocalRedirectIfSafe(returnUrl, nameof(Notifications));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkAllNotificationsRead()
    {
        var studentId = User.GetUserId();
        var unread = await _db.ProposalNotifications
            .Where(n => n.RecipientUserId == studentId && !n.IsRead).ToListAsync();
        foreach (var note in unread) note.IsRead = true;
        if (unread.Count > 0) await _db.SaveChangesAsync();
        return RedirectToAction(nameof(Notifications));
    }

    [HttpGet]
    public async Task<IActionResult> ProposalGroupCount(string? coAuthorIds)
    {
        var studentId = User.GetUserId();
        var me = await _db.Users.AsNoTracking().FirstAsync(u => u.Id == studentId);
        var (coAuthors, error) = await FindCoAuthorsAsync(coAuthorIds, me.IdNumber);
        if (error != null) return BadRequest(new { message = error });

        var capacity = CapacityFor(await GroupProposalsAsync(new[] { me }.Concat(coAuthors)));
        return Json(new
        {
            capacity.Count,
            capacity.Limit,
            capacity.Remaining,
            capacity.AtLimit,
            capacity.AllRejected,
            capacity.HasApproved,
            capacity.CanSubmitNew,
            capacity.CanResubmit,
            message = capacity.Message
        });
    }

    // ---------- helpers ----------
    private void ValidateDocument(SubmitProposalViewModel model)
    {
        if (model.PdfFile == null || model.PdfFile.Length == 0)
            ModelState.AddModelError(nameof(model.PdfFile), "Please choose a PDF or DOCX file.");
        else if (!IsAllowedDocument(model.PdfFile, out var formatError))
            ModelState.AddModelError(nameof(model.PdfFile), formatError);
        else if (model.PdfFile.Length > MaxFileSize)
            ModelState.AddModelError(nameof(model.PdfFile), "The file is larger than 20 MB.");
    }

    private Task<bool> FacultyExistsAsync(int facultyId) =>
        _db.Users.AnyAsync(u => u.Id == facultyId && u.Role == UserRole.Faculty && !u.IsDeleted);

    // Turns "ID1, ID2" into student accounts; returns an error message when something is wrong
    private async Task<(List<User> CoAuthors, string? Error)> FindCoAuthorsAsync(string? ids, string myIdNumber)
    {
        var requested = (ids ?? "")
            .Split(new[] { ',', ';', ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(IdNumberRules.Normalize)
            .Where(x => x != myIdNumber)
            .Distinct()
            .ToList();

        if (requested.Count > MaxCoAuthors)
            return (new List<User>(), $"You can add up to {MaxCoAuthors} co-authors.");
        if (requested.Count == 0)
            return (new List<User>(), null);

        var found = await _db.Users
            .Where(u => requested.Contains(u.IdNumber) && u.Role == UserRole.Student && !u.IsDeleted)
            .ToListAsync();

        var missing = requested.Except(found.Select(u => u.IdNumber)).ToList();
        if (missing.Count > 0)
            return (found, $"No student account found for: {string.Join(", ", missing)}. Co-authors need an account made by the admin.");

        return (found, null);
    }

    private static List<SelectedMemberViewModel> ToSelectedMembers(IEnumerable<User> users) =>
        users.Select(user => new SelectedMemberViewModel
        {
            IdNumber = user.IdNumber,
            FullName = user.FullName
        }).ToList();

    // Group identity is the exact set of user records, normalized so member order does not matter.
    private static string GroupSignature(IEnumerable<User> users) =>
        string.Join(",", users.Select(user => user.Id).Distinct().OrderBy(id => id));

    // Counts all non-deleted proposals belonging to this exact member set, so a reordered group
    // cannot create an extra slot. The includes make GetAuthors() reliable for in-memory and EF providers.
    private async Task<List<Proposal>> GroupProposalsAsync(IEnumerable<User> members)
    {
        var signature = GroupSignature(members);
        var proposals = await _db.Proposals
            .Include(proposal => proposal.Student)
            .Include(proposal => proposal.CoAuthors)
            .Where(proposal => !proposal.IsDeleted)
            .ToListAsync();

        return proposals.Where(proposal => proposal.Student != null
            && GroupSignature(proposal.GetAuthors()) == signature).ToList();
    }

    private async Task<int> GroupProposalCountAsync(IEnumerable<User> members) =>
        (await GroupProposalsAsync(members)).Count;

    private static string NormalizeSource(string? source) => source?.ToLowerInvariant() switch
    {
        "archive" => "archive",
        _ => "all"
    };

    private static int? NormalizeYear(int? year) =>
        year.HasValue && year.Value >= 1900 && year.Value <= 2100 ? year.Value : null;

    private IActionResult LocalRedirectIfSafe(string? returnUrl, string fallbackAction) =>
        !string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl)
            ? Redirect(returnUrl)
            : RedirectToAction(fallbackAction);

    private static bool IsAllowedDocument(IFormFile file, out string error)
    {
        var extension = Path.GetExtension(file.FileName);
        var isPdf = extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase);
        var isDocx = extension.Equals(".docx", StringComparison.OrdinalIgnoreCase);
        if (!isPdf && !isDocx)
        {
            error = "Upload a PDF or DOCX file.";
            return false;
        }

        // Content type is advisory (browsers can send octet-stream), but an obviously wrong MIME type
        // is rejected before the parser is invoked. Real content is verified while extracting text.
        var mime = (file.ContentType ?? "").Split(';')[0].Trim().ToLowerInvariant();
        var validMime = mime.Length == 0 || mime == "application/octet-stream"
            || (isPdf && mime is "application/pdf" or "application/x-pdf")
            || (isDocx && mime == "application/vnd.openxmlformats-officedocument.wordprocessingml.document");
        if (!validMime)
        {
            error = isPdf ? "Upload a valid PDF file." : "Upload a valid DOCX file.";
            return false;
        }

        error = "";
        return true;
    }

    // Only the main author can edit. An approved proposal is final and never editable.
    // A revision request is always allowed; a rejected proposal is revisable after the group
    // reaches three rejections, or after another proposal of the group is approved.
    private async Task<Proposal?> LoadEditableAsync(int id)
    {
        var studentId = User.GetUserId();
        var proposal = await _db.Proposals
            .Include(p => p.Student).Include(p => p.CoAuthors).Include(p => p.Matches)
            .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted && p.StudentId == studentId);
        if (proposal == null) return null;

        if (proposal.Status == ProposalStatus.Approved) return null;

        // Once any proposal of this group is approved, every other proposal is locked.
        var group = await GroupProposalsAsync(proposal.GetAuthors());
        var capacity = CapacityFor(group);
        if (capacity.HasApproved) return null;

        if (proposal.Status == ProposalStatus.RevisionRequested) return proposal;
        if (!IsAdviserRejection(proposal)) return null;
        return capacity.CanResubmit ? proposal : null;
    }

    private async Task<GroupCapacityViewModel> PrepareEditAsync(Proposal proposal)
    {
        await LoadFacultyAsync();
        ViewBag.Editing = proposal;
        ViewBag.Limits = await _sim.GetLimitsAsync();
        var capacity = CapacityFor(await GroupProposalsAsync(proposal.GetAuthors()));
        ViewBag.Capacity = capacity;
        return capacity;
    }

    private async Task LoadFacultyAsync() =>
        ViewBag.Faculty = await _db.Users.AsNoTracking()
            .Where(u => u.Role == UserRole.Faculty && !u.IsDeleted).OrderBy(u => u.FullName).ToListAsync();
}
