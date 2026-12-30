using System.Globalization;
using System.Text;
using ModLoader.Core.Models;

namespace ModLoader.Core.Search;

/// <summary>
/// Text normalization for the smart search:
/// Unicode compatibility decomposition, case folding, diacritic removal,
/// German umlaut rules (ä/a, ö/o, ü/u, ß/ss) and separator folding (space, hyphen, underscore).
/// Cyrillic and Latin letters stay separate; no transliteration happens here.
/// </summary>
public static class SearchNormalizer
{
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var decomposed = text.Normalize(NormalizationForm.FormKD);
        var sb = new StringBuilder(decomposed.Length);

        foreach (var ch in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            switch (ch)
            {
                case 'ß':
                case 'ẞ':
                    sb.Append("ss");
                    continue;
                case 'ä':
                case 'Ä':
                    sb.Append('a');
                    continue;
                case 'ö':
                case 'Ö':
                    sb.Append('o');
                    continue;
                case 'ü':
                case 'Ü':
                    sb.Append('u');
                    continue;
                case 'æ':
                case 'Æ':
                    sb.Append("ae");
                    continue;
                case 'œ':
                case 'Œ':
                    sb.Append("oe");
                    continue;
                case 'ø':
                case 'Ø':
                    sb.Append('o');
                    continue;
                case 'ł':
                case 'Ł':
                    sb.Append('l');
                    continue;
            }

            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
            else
            {
                // Spaces, hyphens, underscores, punctuation and symbols all become one separator.
                sb.Append(' ');
            }
        }

        // Collapse repeated separators.
        var result = new StringBuilder(sb.Length);
        var lastWasSpace = true;
        foreach (var ch in sb.ToString())
        {
            if (ch == ' ')
            {
                if (!lastWasSpace)
                {
                    result.Append(' ');
                }

                lastWasSpace = true;
            }
            else
            {
                result.Append(ch);
                lastWasSpace = false;
            }
        }

        return result.ToString().Trim();
    }

    public static string[] Tokens(string? text)
    {
        var normalized = Normalize(text);
        return normalized.Length == 0
            ? Array.Empty<string>()
            : normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}

/// <summary>One mod with a relevance score.</summary>
public sealed record ScoredMod
{
    public required ModItem Item { get; init; }
    public double Score { get; init; }
    public string? MatchedField { get; init; }
}

/// <summary>
/// Ranks modifications for a query. Exact title matches come first, then prefix and substring matches,
/// partial token matches, and finally fuzzy matches for typos (Levenshtein distance 1-2).
/// Searches title, author, tags, category and description.
/// </summary>
public static class SmartMatcher
{
    public static double Score(ModItem item, string? query)
    {
        var normalizedQuery = SearchNormalizer.Normalize(query);
        if (normalizedQuery.Length == 0)
        {
            return 1;
        }

        var title = SearchNormalizer.Normalize(item.Title);
        var queryTokens = normalizedQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        double best = 0;

        if (title.Equals(normalizedQuery, StringComparison.Ordinal))
        {
            best = 1000;
        }
        else if (title.StartsWith(normalizedQuery, StringComparison.Ordinal))
        {
            best = 500;
        }
        else if (title.Contains(normalizedQuery, StringComparison.Ordinal))
        {
            best = 300;
        }

        var fields = new (string Text, double Weight)[]
        {
            (title, 10),
            (SearchNormalizer.Normalize(item.Author), 6),
            (SearchNormalizer.Normalize(item.Category), 5),
            (SearchNormalizer.Normalize(item.Tags is { Count: > 0 } ? string.Join(' ', item.Tags) : null), 6),
            (SearchNormalizer.Normalize(item.Description), 3)
        };

        var titleTokens = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        double tokenTotal = 0;
        var allTokensMatched = true;

        foreach (var queryToken in queryTokens)
        {
            double tokenBest = 0;
            foreach (var (text, weight) in fields)
            {
                if (text.Length == 0)
                {
                    continue;
                }

                foreach (var fieldToken in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var quality = TokenQuality(queryToken, fieldToken);
                    if (quality > 0)
                    {
                        tokenBest = Math.Max(tokenBest, quality * weight);
                    }
                }

                // Whole-field substring is a strong signal for multi-word queries.
                if (queryToken.Length >= 3 && text.Contains(queryToken, StringComparison.Ordinal))
                {
                    tokenBest = Math.Max(tokenBest, 0.75 * weight);
                }
            }

            if (tokenBest <= 0)
            {
                allTokensMatched = false;
                break;
            }

            tokenTotal += tokenBest;
        }

        if (!allTokensMatched)
        {
            return 0;
        }

        // Bonus when every query token is present in the title.
        var inTitle = queryTokens.All(qt => titleTokens.Any(tt => TokenQuality(qt, tt) >= 0.8));
        var score = tokenTotal + (inTitle ? 80 : 0);

        // Longer queries that match tightly rank higher than short coincidental matches.
        if (insideQueryOrder(title, queryTokens))
        {
            score += 40;
        }

        return Math.Max(best, score);
    }

    public static IReadOnlyList<ScoredMod> Rank(IEnumerable<ModItem> items, string? query, int limit = int.MaxValue)
    {
        var scored = new List<ScoredMod>();
        foreach (var item in items)
        {
            var score = Score(item, query);
            if (score > 0)
            {
                scored.Add(new ScoredMod { Item = item, Score = score });
            }
        }

        return scored
            .OrderByDescending(s => s.Score)
            .ThenByDescending(s => s.Item.Downloads ?? 0)
            .ThenBy(s => s.Item.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(limit)
            .ToList();
    }

    private static bool insideQueryOrder(string title, IReadOnlyList<string> queryTokens)
    {
        if (queryTokens.Count == 0)
        {
            return false;
        }

        var index = title.IndexOf(queryTokens[0], StringComparison.Ordinal);
        if (index < 0)
        {
            return false;
        }

        for (var i = 1; i < queryTokens.Count; i++)
        {
            var next = title.IndexOf(queryTokens[i], index + 1, StringComparison.Ordinal);
            if (next < 0)
            {
                return false;
            }

            index = next;
        }

        return true;
    }

    /// <summary>Returns 1 for equal tokens, lower values for prefix/contains/fuzzy, 0 for no match.</summary>
    private static double TokenQuality(string queryToken, string fieldToken)
    {
        if (queryToken.Length == 0 || fieldToken.Length == 0)
        {
            return 0;
        }

        if (fieldToken.Equals(queryToken, StringComparison.Ordinal))
        {
            return 1.0;
        }

        if (fieldToken.StartsWith(queryToken, StringComparison.Ordinal) && queryToken.Length >= 2)
        {
            return 0.9;
        }

        if (queryToken.Length >= 3 && fieldToken.Contains(queryToken, StringComparison.Ordinal))
        {
            return 0.78;
        }

        if (fieldToken.Length >= 3 && queryToken.Contains(fieldToken, StringComparison.Ordinal))
        {
            return 0.7;
        }

        // Fuzzy matching for typos. Short tokens need an exact match, otherwise everything matches.
        var maxDistance = queryToken.Length switch
        {
            >= 8 => 2,
            >= 4 => 1,
            _ => 0
        };

        if (maxDistance == 0)
        {
            return 0;
        }

        var distance = Levenshtein(queryToken, fieldToken);
        if (distance == 0)
        {
            return 1.0;
        }

        if (distance <= maxDistance)
        {
            return 0.62 - 0.08 * distance;
        }

        return 0;
    }

    public static int Levenshtein(string a, string b)
    {
        if (a.Length == 0)
        {
            return b.Length;
        }

        if (b.Length == 0)
        {
            return a.Length;
        }

        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(
                    Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}
