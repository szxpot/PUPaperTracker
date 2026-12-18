using Microsoft.EntityFrameworkCore;
using PUPaperTracker.Data;
using PUPaperTracker.Helpers;
using PUPaperTracker.Models;

namespace PUPaperTracker.Services;

// What a paper check returns
public class PaperCheckResult
{
    public List<SimilarityMatch> Matches { get; set; } = new();

    // The highest similarity found for each check, and whether it is above that check's limit
    public double TitlePercent { get; set; }
    public double AbstractPercent { get; set; }
    public double PdfPercent { get; set; }
    public bool TitleFlagged { get; set; }
    public bool AbstractFlagged { get; set; }
    public bool PdfFlagged { get; set; }

    public bool IsFlagged => TitleFlagged || AbstractFlagged || PdfFlagged;
}

public class SimilarityService
{
    private readonly AppDbContext _db;
    private readonly ArchiveCache _cache;

    public SimilarityService(AppDbContext db, ArchiveCache cache)
    {
        _db = db;
        _cache = cache;
    }

    // The maximum allowed similarity for the title, the abstract and the PDF (set by the admin)
    public Task<AppSetting> GetLimitsAsync() => _db.Settings.AsNoTracking().FirstAsync();

    // Runs three SEPARATE checks against the historical archive (papers uploaded by the admin
    // + titles approved by advisers): the research title, the abstract and the full manuscript (PDF text).
    // A check that goes ABOVE its own limit is flagged for manual examination by the adviser.
    // Proposals that are pending or being revised are not compared, because they are not approved.
    public async Task<PaperCheckResult> CheckPaperAsync(string title, string? abstractText, string text)
    {
        var limits = await GetLimitsAsync();
        var papers = await _cache.GetAsync(_db);   // prepared once, see ArchiveCache

        var myTitle = TextMatch.Keywords(title);
        var myAbstract = TextMatch.ShingleHashes(abstractText ?? "");
        var myText = TextMatch.ShingleHashes(text);

        var all = new List<SimilarityMatch>(papers.Count);
        foreach (var paper in papers)
        {
            var titlePercent = TextMatch.Similarity(myTitle, paper.TitleWords);
            var abstractPercent = Containment(myAbstract, paper.AbstractShingles);
            var pdfPercent = Containment(myText, paper.TextShingles);

            all.Add(new SimilarityMatch
            {
                MatchedTitle = paper.Title,
                Source = paper.Approved ? "Approved proposal" : "Archive",
                TitlePercent = titlePercent,
                AbstractPercent = abstractPercent,
                PdfPercent = pdfPercent,
                TitleFlagged = titlePercent > limits.TitleThreshold,
                AbstractFlagged = abstractPercent > limits.AbstractThreshold,
                PdfFlagged = pdfPercent > limits.PdfThreshold
            });
        }

        // The highest value of each check over all papers, compared with that check's own limit
        var result = new PaperCheckResult
        {
            TitlePercent = all.Count > 0 ? all.Max(m => m.TitlePercent) : 0,
            AbstractPercent = all.Count > 0 ? all.Max(m => m.AbstractPercent) : 0,
            PdfPercent = all.Count > 0 ? all.Max(m => m.PdfPercent) : 0
        };
        result.TitleFlagged = result.TitlePercent > limits.TitleThreshold;
        result.AbstractFlagged = result.AbstractPercent > limits.AbstractThreshold;
        result.PdfFlagged = result.PdfPercent > limits.PdfThreshold;

        // The 5 closest papers: ranked by how far each check is over its own limit, so flagged papers come first
        result.Matches = all
            .Select(m => new
            {
                Match = m,
                Ratio = Math.Max(m.TitlePercent / limits.TitleThreshold,
                        Math.Max(m.AbstractPercent / limits.AbstractThreshold, m.PdfPercent / limits.PdfThreshold))
            })
            .Where(x => x.Ratio > 0)
            .OrderByDescending(x => x.Ratio)
            .Take(5)
            .Select(x => x.Match)
            .ToList();

        return result;
    }

    // Compares only a title against the titles in the historical archive (typos are tolerated)
    public async Task<List<SimilarityMatch>> CheckTitleAsync(string title)
    {
        var limits = await GetLimitsAsync();
        var papers = await _cache.GetAsync(_db);
        var mine = TextMatch.Keywords(title);

        return papers.Select(paper =>
            {
                var percent = TextMatch.Similarity(mine, paper.TitleWords);
                return new SimilarityMatch
                {
                    MatchedTitle = paper.Title,
                    Source = paper.Approved ? "Approved proposal" : "Archive",
                    TitlePercent = percent,
                    TitleFlagged = percent > limits.TitleThreshold
                };
            })
            .Where(r => r.TitlePercent > 0)
            .OrderByDescending(r => r.TitlePercent)
            .Take(5).ToList();
    }

    // What percent of MY phrases also appear in the other text?
    private static double Containment(HashSet<int> mine, HashSet<int> other)
    {
        if (mine.Count == 0 || other.Count == 0) return 0;

        var shared = 0;
        foreach (var phrase in mine)
            if (other.Contains(phrase)) shared++;

        return shared * 100.0 / mine.Count;
    }
}
