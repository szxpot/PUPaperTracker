using Microsoft.EntityFrameworkCore;
using PUPaperTracker.Data;
using PUPaperTracker.Helpers;
using PUPaperTracker.Models;

namespace PUPaperTracker.Services;

// The capstone repository is the historical archive: papers uploaded by the admin
// + research titles approved by advisers (copied into the archive when approved)
public class RepositoryService
{
    private const double MinimumRelevance = 0.3;   // share of the search words a paper must match

    private readonly AppDbContext _db;
    private readonly ArchiveService _archive;

    public RepositoryService(AppDbContext db, ArchiveService archive)
    {
        _db = db;
        _archive = archive;
    }

    // Typo-tolerant search over title, authors, abstract and year. The closest papers come first,
    // so "MoBilE adn WbE BasdE" still finds "Web-Based ... Mobile ...".
    public async Task<List<RepositoryItem>> SearchAsync(string? q)
    {
        // The public repository shows finished papers only. Approved proposals stay in the similarity
        // archive (ProposalId != null) but are not research papers, so they are not listed here.
        var papers = await _db.ArchivePapers.AsNoTracking()
            .Where(a => !a.IsDeleted && a.ProposalId == null)
            .Select(a => new { a.Id, a.Title, a.Authors, a.Year, a.Abstract, a.FileName, a.ProposalId })
            .ToListAsync();

        var words = TextMatch.Keywords(q);

        var ranked = papers
            .Select(a => new
            {
                Paper = a,
                Score = words.Count == 0 ? 1.0 : Relevance(words, a.Title, a.Authors, a.Abstract, a.Year)
            })
            .Where(r => words.Count == 0 || r.Score >= MinimumRelevance)
            .OrderByDescending(r => r.Score)
            .ThenByDescending(r => r.Paper.Year)
            .ThenBy(r => r.Paper.Title);

        return ranked.Select(r => new RepositoryItem
        {
            Id = r.Paper.Id,
            Title = r.Paper.Title,
            Authors = r.Paper.Authors,
            Year = r.Paper.Year,
            Abstract = r.Paper.Abstract,
            FileName = r.Paper.FileName,
            Source = r.Paper.ProposalId != null ? "Approved proposal" : "Archive",
            HasDocument = !string.IsNullOrWhiteSpace(r.Paper.FileName),
            DocumentAvailable = _archive.ResolvePdfPath(r.Paper.FileName) != null
        }).ToList();
    }

    // V2 page state: keeps the typo-tolerant search and adds filters / designed result states.
    public async Task<RepositoryPageViewModel> SearchPageAsync(RepositoryPageViewModel page)
    {
        try
        {
            page.HasAnyPapers = await _db.ArchivePapers.AsNoTracking()
                .AnyAsync(a => !a.IsDeleted && a.ProposalId == null);
            var items = await SearchAsync(page.Query);

            if (page.Source == "archive")
                items = items.Where(i => i.Source == "Archive").ToList();

            if (page.YearFrom.HasValue)
                items = items.Where(i => i.Year >= page.YearFrom.Value).ToList();
            if (page.YearTo.HasValue)
                items = items.Where(i => i.Year <= page.YearTo.Value).ToList();

            page.Items = items;
        }
        catch (Exception)
        {
            // A failed search must show the designed error state instead of taking the page down.
            page.Items = new List<RepositoryItem>();
            page.Error = "The repository could not be loaded. Please try again.";
        }
        return page;
    }

    public Task<ArchivePaper?> FindAsync(int id) => _db.ArchivePapers.AsNoTracking()
        .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted);

    // Repository papers only: finished archive records (not approved proposals) that are not deleted.
    // Both Guest and Student repository details and PDF routes use this same eligibility rule.
    public Task<ArchivePaper?> FindRepositoryPaperAsync(int id) => _db.ArchivePapers.AsNoTracking()
        .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted && p.ProposalId == null);

    // 0-1: how well the search words are found in a paper (title counts most, then authors, then abstract)
    private static double Relevance(List<string> words, string title, string authors, string? abstractText, int year)
    {
        var titleWords = TextMatch.Keywords(title);
        var authorWords = TextMatch.Keywords(authors);
        var abstractWords = TextMatch.Keywords(abstractText);

        double total = 0;
        foreach (var word in words)
        {
            var best = Math.Max(Best(word, titleWords),
                       Math.Max(Best(word, authorWords) * 0.9, Best(word, abstractWords) * 0.7));
            if (word == year.ToString()) best = 1;
            total += best;
        }
        return total / words.Count;
    }

    private static double Best(string word, List<string> candidates)
    {
        double best = 0;
        foreach (var c in candidates)
        {
            var score = TextMatch.WordScore(word, c);
            if (score < 0.9 && word.Length >= 3 && c.StartsWith(word)) score = 0.9;   // half-typed word
            best = Math.Max(best, score);
        }
        return best;
    }
}
