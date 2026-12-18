using System.Text.RegularExpressions;

namespace PUPaperTracker.Helpers;

// Typo-tolerant word matching, used by the repository search and the title similarity.
public static class TextMatch
{
    private static readonly HashSet<string> Fillers = new()
    {
        "a", "an", "and", "the", "of", "for", "in", "on", "to", "with", "using",
        "by", "at", "from", "is", "are", "as", "its", "into", "or"
    };

    // Lowercase words without filler words, so "MoBilE adn WbE" becomes: mobile, wbe
    public static List<string> Keywords(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new List<string>();

        return Regex.Matches(text.ToLowerInvariant(), "[a-z0-9]+")
            .Select(m => m.Value)
            .Where(w => w.Length >= 2 && !IsFiller(w))
            .ToList();
    }

    private static readonly Regex WordRegex = new("[a-z0-9]+", RegexOptions.Compiled);

    // Turns a text into a set of numbers, one for every phrase of 3 consecutive words (lowercase).
    // Comparing numbers is much faster than comparing strings and needs far less memory.
    public static HashSet<int> ShingleHashes(string text, int size = 3)
    {
        var lower = text.ToLowerInvariant();
        var hashes = new HashSet<int>();
        var window = new int[size];
        var count = 0;

        foreach (var match in WordRegex.EnumerateMatches(lower))
        {
            window[count % size] = string.GetHashCode(lower.AsSpan(match.Index, match.Length));
            count++;

            if (count >= size)
                hashes.Add(CombineWindow(window, count - size, size));   // the last `size` words, in order
        }

        // A text shorter than one phrase counts as a single phrase
        if (count > 0 && count < size)
            hashes.Add(CombineWindow(window, 0, count));

        return hashes;
    }

    private static int CombineWindow(int[] window, int start, int length)
    {
        var hash = new HashCode();
        for (var i = start; i < start + length; i++)
            hash.Add(window[i % window.Length]);
        return hash.ToHashCode();
    }

    private static bool IsFiller(string word)
    {
        if (Fillers.Contains(word)) return true;
        if (word.Length != 3) return false;

        // a typo made by swapping two neighbouring letters, e.g. "adn" for "and"
        for (var i = 0; i < 2; i++)
        {
            var chars = word.ToCharArray();
            (chars[i], chars[i + 1]) = (chars[i + 1], chars[i]);
            if (Fillers.Contains(new string(chars))) return true;
        }
        return false;
    }

    // 1 for the same word, a little less for a word with small typos
    // (a wrong, missing, extra or swapped letter), 0 for different words
    public static double WordScore(string a, string b)
    {
        if (a == b) return 1;
        if (a.Any(char.IsDigit) || b.Any(char.IsDigit)) return 0;   // numbers must match exactly

        var longest = Math.Max(a.Length, b.Length);
        var allowed = longest <= 2 ? 0 : longest <= 5 ? 1 : longest <= 8 ? 2 : 3;
        if (Math.Abs(a.Length - b.Length) > allowed) return 0;

        var distance = Distance(a, b);
        return distance <= allowed ? 1 - 0.1 * distance : 0;
    }

    // Typo-tolerant similarity (0-100) of two keyword lists: every word of A is paired with
    // the closest unused word of B, then shared words / all distinct words (like Jaccard)
    public static double Similarity(List<string> a, List<string> b)
    {
        if (a.Count == 0 || b.Count == 0) return 0;

        var used = new bool[b.Count];
        double matched = 0;

        foreach (var word in a)
        {
            var best = -1;
            var bestScore = 0.0;
            for (var i = 0; i < b.Count; i++)
            {
                if (used[i]) continue;
                var score = WordScore(word, b[i]);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = i;
                }
            }

            if (best >= 0)
            {
                used[best] = true;
                matched += bestScore;
            }
        }

        var total = a.Count + b.Count - matched;
        return matched * 100.0 / total;
    }

    // Edit distance where swapping two neighbouring letters counts as one edit
    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);

                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        }
        return d[a.Length, b.Length];
    }
}
