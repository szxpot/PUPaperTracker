using System.ComponentModel.DataAnnotations;

namespace PUPaperTracker.Models;

public class LoginViewModel
{
    [Required(ErrorMessage = "Enter your webmail."), Display(Name = "Webmail Account")]
    public string Email { get; set; } = "";

    [Required(ErrorMessage = "Enter your password."), DataType(DataType.Password)]
    public string Password { get; set; } = "";
}

public class ChangePasswordViewModel
{
    [Required, DataType(DataType.Password), Display(Name = "Current password")]
    public string CurrentPassword { get; set; } = "";

    [Required, StringLength(100, MinimumLength = 8), DataType(DataType.Password), Display(Name = "New password")]
    public string NewPassword { get; set; } = "";

    [Required, DataType(DataType.Password), Compare("NewPassword", ErrorMessage = "Passwords do not match."), Display(Name = "Confirm new password")]
    public string ConfirmPassword { get; set; } = "";
}

public class SubmitProposalViewModel
{
    [Required, StringLength(250)]
    public string Title { get; set; } = "";

    public string? Abstract { get; set; }

    [Display(Name = "Co-authors (ID numbers)")]
    public string? CoAuthorIds { get; set; }

    [Display(Name = "Adviser / Panelist")]
    public int FacultyId { get; set; }

    [Display(Name = "Proposal (PDF)")]
    public IFormFile? PdfFile { get; set; }

    // Populated from existing User records for the member chips in the V2 form.
    public List<SelectedMemberViewModel> SelectedMembers { get; set; } = new();

    // V2 "Submit Capacity": filled by the controller for the exact group on the form.
    public GroupCapacityViewModel Capacity { get; set; } = new();
}

public class SelectedMemberViewModel
{
    public string IdNumber { get; set; } = "";
    public string FullName { get; set; } = "";
}

// V2 "Submit Capacity" / "Proposal Counter Bar". The count is for one exact group of students.
public class GroupCapacityViewModel
{
    public int Count { get; set; }
    public int Limit { get; set; } = 3;
    public int RejectionCount { get; set; }
    public int RequiredRejections { get; set; } = 3;
    public bool AllRejected { get; set; }
    public bool HasApproved { get; set; }
    public bool LookupFailed { get; set; }

    public int Remaining => Math.Max(0, Limit - Count);
    public bool AtLimit => Count >= Limit;
    // Once a group has an approved proposal, no new submission is allowed.
    public bool CanSubmitNew => !AtLimit && !LookupFailed && !HasApproved;
    // A group can resubmit a rejected proposal only after three rejections and before any approval.
    public bool CanResubmit => !LookupFailed && !HasApproved && AtLimit && AllRejected;

    public string Message => LookupFailed
        ? "Group capacity is unavailable right now. Try again before submitting."
        : HasApproved
            ? "Your group already has an approved proposal. All other proposals in this group are locked."
            : AtLimit && AllRejected
                ? "All three adviser responses were rejected. Edit a rejected proposal instead of creating a fourth."
                : AtLimit
                    ? "This research group has reached the three-proposal limit. A new proposal is disabled."
                    : Count == 0
                        ? "No proposal has been submitted by this group yet. Three submission slots are available."
                        : Count == Limit - 1
                            ? "One proposal slot is left for this research group."
                            : $"{Remaining} proposal slots are left for this research group.";
}

public class StudentProposalGroupViewModel
{
    public List<User> Members { get; set; } = new();
    public int ProposalCount { get; set; }
    public string CoAuthorIds { get; set; } = "";

    // V2 proposal list: group-level adviser response, kept separate from ProposalStatus.
    public bool AllRejected { get; set; }
    public bool CanResubmit { get; set; }
    public bool HasApproved { get; set; }
    public int RejectionCount { get; set; }
    public GroupCapacityViewModel Capacity { get; set; } = new();
    public List<Proposal> Proposals { get; set; } = new();
}

// V2 capstone repository page state: search, filters and one of the designed result states.
public class RepositoryPageViewModel
{
    public List<RepositoryItem> Items { get; set; } = new();
    public string? Query { get; set; }
    public string Source { get; set; } = "all";
    public int? YearFrom { get; set; }
    public int? YearTo { get; set; }
    public bool IsGuest { get; set; }
    // V2: authenticated students can add a finished capstone paper from the repository page.
    public bool CanUploadFinishedPaper { get; set; }
    public string? Error { get; set; }
    public bool HasAnyPapers { get; set; }
    public bool FiltersApplied =>
        Source != "all" || YearFrom.HasValue || YearTo.HasValue;

    public string State => !string.IsNullOrEmpty(Error) ? "error"
        : Items.Count > 0 ? "populated"
        : !HasAnyPapers ? "empty"
        : FiltersApplied ? "no-filter-results"
        : !string.IsNullOrWhiteSpace(Query) ? "no-search-results"
        : "empty";
}

// Unread badge shown in the V2 student navbar. Count comes from real notification records.
public class NotificationBellViewModel
{
    public int UnreadCount { get; set; }
    public bool HasUnread => UnreadCount > 0;
    public string Label => HasUnread ? $"{UnreadCount} unread notification{(UnreadCount == 1 ? "" : "s")}" : "Notifications";
}

public class PaperCheckerRequest
{
    [Required, StringLength(250)]
    public string Title { get; set; } = "";

    [Required]
    public string Abstract { get; set; } = "";

    public IFormFile? Document { get; set; }
}

public class PaperCheckerResultViewModel
{
    public double OverallPercent => Math.Max(TitlePercent, Math.Max(AbstractPercent, PdfPercent));
    public double TitlePercent { get; set; }
    public double AbstractPercent { get; set; }
    public double PdfPercent { get; set; }
    public double TitleThreshold { get; set; }
    public double AbstractThreshold { get; set; }
    public double PdfThreshold { get; set; }
    public bool TitleFlagged { get; set; }
    public bool AbstractFlagged { get; set; }
    public bool PdfFlagged { get; set; }
    public bool IsFlagged => TitleFlagged || AbstractFlagged || PdfFlagged;
    public List<PaperMatchViewModel> Matches { get; set; } = new();
}

public class PaperMatchViewModel
{
    public string Title { get; set; } = "";
    public double TitlePercent { get; set; }
    public double AbstractPercent { get; set; }
    public double PdfPercent { get; set; }
}

public class TitleCheckViewModel
{
    [Required, StringLength(250), Display(Name = "Proposed title")]
    public string Title { get; set; } = "";

    public List<SimilarityMatch>? Matches { get; set; }
    public double Threshold { get; set; }
}

public class CreateUserViewModel
{
    [Required, Display(Name = "ID number")]
    public string IdNumber { get; set; } = "";

    [Required, StringLength(50), Display(Name = "First name")]
    public string FirstName { get; set; } = "";

    [StringLength(50), Display(Name = "Last name (optional)")]
    public string? LastName { get; set; }

    [Required, EmailAddress, StringLength(256)]
    public string Email { get; set; } = "";

    [Required, StringLength(100, MinimumLength = 6), DataType(DataType.Password), Display(Name = "Temporary password")]
    public string Password { get; set; } = "";

    public UserRole Role { get; set; }
}

public class ArchiveViewModel
{
    [Required, StringLength(250)]
    public string Title { get; set; } = "";

    [Required, StringLength(250)]
    public string Authors { get; set; } = "";

    [Range(1990, 2100)]
    public int Year { get; set; } = DateTime.Now.Year;

    [Required, StringLength(10000)]
    public string Abstract { get; set; } = "";

    [Display(Name = "Paper (PDF)")]
    public IFormFile? PdfFile { get; set; }
}

// One line of the capstone repository (an archived paper or an approved proposal)
public class RepositoryItem
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Authors { get; set; } = "";
    public int Year { get; set; }
    public string? Abstract { get; set; }
    public string FileName { get; set; } = "";
    public string Source { get; set; } = "";
    // Document indicator shared by Guest and Student repository cards.
    public bool HasDocument { get; set; }
    public bool DocumentAvailable { get; set; }
}

// Shared repository paper details: Guest and Student use the same layout and states.
public class PaperDetailsViewModel
{
    public ArchivePaper Paper { get; set; } = new();
    public bool HasStoredFile { get; set; }
    public bool CanOpenPdf { get; set; }
    public string BackController { get; set; } = "Guest";
    public string BackAction { get; set; } = "Index";
    public string ViewPdfAction { get; set; } = "ViewPublic";
    public string DownloadPdfAction { get; set; } = "DownloadPublic";
}

public class ResetPasswordViewModel
{
    [Required]
    public string Email { get; set; } = "";

    [Required]
    public string Token { get; set; } = "";

    [Required(ErrorMessage = "Enter a new password."), StringLength(100, MinimumLength = 8, ErrorMessage = "Password must be at least 8 characters."), DataType(DataType.Password), Display(Name = "New password")]
    public string NewPassword { get; set; } = "";

    [Required(ErrorMessage = "Confirm your new password."), DataType(DataType.Password), Compare("NewPassword", ErrorMessage = "Passwords do not match."), Display(Name = "Confirm new password")]
    public string ConfirmPassword { get; set; } = "";
}

public class ForgotPasswordViewModel
{
    [Required(ErrorMessage = "Enter your webmail."), EmailAddress(ErrorMessage = "Enter a valid webmail."), Display(Name = "Webmail Account")]
    public string Email { get; set; } = "";
}

// V2 Sign Up: exactly three fields
public class SignUpViewModel
{
    [Required(ErrorMessage = "Please enter a valid @iskolarngbayan.pup.edu.ph webmail address"), EmailAddress(ErrorMessage = "Please enter a valid @iskolarngbayan.pup.edu.ph webmail address"), StringLength(256), Display(Name = "Webmail Account")]
    public string Email { get; set; } = "";

    [Required(ErrorMessage = "Create a password."), StringLength(100, MinimumLength = 8, ErrorMessage = "Password must be at least 8 characters"),
     DataType(DataType.Password), Display(Name = "Create Password")]
    public string Password { get; set; } = "";

    [Required(ErrorMessage = "Passwords do not match"), DataType(DataType.Password),
     Compare("Password", ErrorMessage = "Passwords do not match"), Display(Name = "Confirm Password")]
    public string ConfirmPassword { get; set; } = "";
}

// V2: the 6-digit code from the verification email
public class VerifyOtpViewModel
{
    [Required]
    public string Email { get; set; } = "";

    [Required(ErrorMessage = "Enter the 6-digit code."), RegularExpression(@"^\d{6}$", ErrorMessage = "Enter the 6-digit code.")]
    public string Code { get; set; } = "";
}

public class ThresholdsViewModel
{
    [Range(1, 100, ErrorMessage = "Enter a number from 1 to 100."), Display(Name = "Research title (%)")]
    public double TitleThreshold { get; set; }

    [Range(1, 100, ErrorMessage = "Enter a number from 1 to 100."), Display(Name = "Abstract (%)")]
    public double AbstractThreshold { get; set; }

    [Range(1, 100, ErrorMessage = "Enter a number from 1 to 100."), Display(Name = "Full manuscript / PDF (%)")]
    public double PdfThreshold { get; set; }
}
