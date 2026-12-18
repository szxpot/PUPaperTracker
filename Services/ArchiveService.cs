using PUPaperTracker.Data;
using PUPaperTracker.Models;

namespace PUPaperTracker.Services;

// Adds finished papers to the historical archive. Used by the admin archive page and the V2
// "Upload a Finished Paper" workflow so both paths share the same validation and storage logic.
public class ArchiveService
{
    public const long MaxFileSize = 20 * 1024 * 1024; // 20 MB

    private readonly AppDbContext _db;
    private readonly PdfTextService _pdf;
    private readonly ArchiveCache _cache;
    private readonly IWebHostEnvironment _env;

    public ArchiveService(AppDbContext db, PdfTextService pdf, ArchiveCache cache, IWebHostEnvironment env)
    {
        _db = db;
        _pdf = pdf;
        _cache = cache;
        _env = env;
    }

    // Returns an error message for an invalid upload, or null when the PDF can be stored.
    public string? ValidatePdf(IFormFile? file)
    {
        if (file == null || file.Length == 0)
            return "Please choose a PDF file.";
        if (!file.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            return "Only PDF files are allowed.";
        if (file.Length > MaxFileSize)
            return "The file is larger than 20 MB.";
        return null;
    }

    // Saves the PDF, extracts its text and adds the finished paper to the archive.
    // Throws InvalidDataException when the document is not a readable text-based PDF.
    public async Task<ArchivePaper> AddPaperAsync(string title, string authors, int year, string? abstractText,
        IFormFile pdf, int? proposalId = null)
    {
        var (storedName, text) = await _pdf.SaveAndExtractAsync(pdf);

        var paper = new ArchivePaper
        {
            Title = title,
            Authors = authors,
            Year = year,
            Abstract = abstractText,
            FileName = storedName,
            ExtractedText = text,
            ProposalId = proposalId
        };

        _db.ArchivePapers.Add(paper);
        await _db.SaveChangesAsync();
        _cache.Invalidate();
        return paper;
    }

    // Returns the stored PDF path for a public finished paper, or null when the record has no usable PDF.
    public string? ResolvePublicPdfPath(ArchivePaper paper) => ResolvePdfPath(paper.FileName);

    // Returns the usable stored PDF path for a stored file name, or null when the file is missing or unsafe.
    public string? ResolvePdfPath(string? fileName)
    {
        var storedName = fileName ?? "";
        if (string.IsNullOrWhiteSpace(storedName)
            || storedName.Contains('/') || storedName.Contains('\\')
            || Path.GetFileName(storedName) != storedName
            || !storedName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            return null;

        var folder = Path.GetFullPath(Path.Combine(_env.WebRootPath, "uploads"));
        var path = Path.GetFullPath(Path.Combine(folder, storedName));
        if (!path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return null;

        return System.IO.File.Exists(path) ? path : null;
    }

    // Friendly filename for downloads, based on the paper title instead of the internal stored name.
    public string BuildPdfDownloadName(ArchivePaper paper)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string((paper.Title ?? "")
            .Select(ch => invalid.Contains(ch) || char.IsControl(ch) ? ' ' : ch)
            .ToArray());
        var name = string.Join(' ', cleaned.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (name.Length > 100) name = name[..100].Trim();
        if (string.IsNullOrWhiteSpace(name)) name = $"paper-{paper.Id}";
        return name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? name : name + ".pdf";
    }
}
