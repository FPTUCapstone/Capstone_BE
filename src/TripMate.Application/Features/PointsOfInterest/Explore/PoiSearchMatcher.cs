using System.Globalization;
using System.Text;

namespace TripMate.Application.Features.PointsOfInterest.Explore;

internal readonly record struct SearchQueryToken(string Lower, string Ascii, bool HasDiacritics);

internal sealed record PreparedSearchQuery(string LowerTrimmed, SearchQueryToken[] Tokens);

internal static class PoiSearchMatcher
{
    // Above any word score (at most 145), and below a full word match on the name (80).
    private const int ExactNameScore = 150;
    private const int PartOfNameScore = 70;
    private const int MinCompactQueryLength = 4;

    internal static string NormalizeLower(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        return input.Normalize(NormalizationForm.FormC).ToLowerInvariant();
    }

    internal static string NormalizeAscii(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var normalized = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            sb.Append(ch switch
            {
                'đ' or 'Đ' => 'd',
                _ => char.ToLowerInvariant(ch),
            });
        }

        return sb.ToString();
    }

    internal static string Compact(string text) => string.Concat(text.Where(char.IsLetterOrDigit));

    internal static string[] Tokenize(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var tokens = new List<string>();
        var start = -1;
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsLetterOrDigit(text[i]))
            {
                if (start < 0)
                {
                    start = i;
                }
            }
            else if (start >= 0)
            {
                tokens.Add(text[start..i]);
                start = -1;
            }
        }

        if (start >= 0)
        {
            tokens.Add(text[start..]);
        }

        return tokens.Count == 0 ? [] : [.. tokens];
    }

    internal static string GetVietnameseCategoryAliases(string? categoryName) =>
        NormalizeAscii(categoryName).Trim() switch
        {
            "food & drink" or "culinary" or "food" or "restaurant" => "ẩm thực",
            "shopping" => "mua sắm",
            "nature" or "natural attraction" => "thiên nhiên",
            "beach" => "bãi biển",
            "culture" => "văn hóa",
            "heritage" => "di sản",
            "history" or "historical" => "lịch sử",
            "attraction" or "landmark" => "danh lam thắng cảnh",
            "entertainment" => "giải trí",
            "nightlife" => "về đêm giải trí",
            "accommodation" or "hotel" or "resort" => "lưu trú khách sạn",
            "transport" or "transportation" => "giao thông",
            "spiritual" => "tâm linh",
            "wellness" or "spa" => "thư giãn",
            "cafe" or "coffee" => "cà phê",
            _ => string.Empty,
        };

    internal static PreparedSearchQuery PrepareQuery(string rawSearch)
    {
        var trimmed = rawSearch.Trim();
        var lowerTrimmed = NormalizeLower(trimmed);
        var lowerTokens = Tokenize(lowerTrimmed);
        if (lowerTokens.Length == 0)
        {
            return new PreparedSearchQuery(lowerTrimmed, []);
        }

        var tokens = new SearchQueryToken[lowerTokens.Length];
        for (var i = 0; i < lowerTokens.Length; i++)
        {
            var lower = lowerTokens[i];
            var ascii = NormalizeAscii(lower);
            tokens[i] = new SearchQueryToken(
                lower,
                ascii,
                !string.Equals(lower, ascii, StringComparison.Ordinal));
        }

        return new PreparedSearchQuery(lowerTrimmed, tokens);
    }

    /// <summary>
    /// QA 2026-12-19 (F05): a place is also found by its other names and without spaces. A query typed with
    /// diacritics keeps them, like the word matching below.
    /// </summary>
    internal static int Score(CachedPoiEntry poi, PreparedSearchQuery query)
    {
        var wordScore = WordScore(poi, query);
        var compact = Compact(query.LowerTrimmed);
        if (compact.Length == 0)
        {
            return wordScore;
        }

        var hasDiacritics = !string.Equals(compact, NormalizeAscii(compact), StringComparison.Ordinal);
        var knownAs = hasDiacritics ? poi.LowerKnownAs : poi.AsciiKnownAs;
        if (knownAs.Any(name => string.Equals(name, compact, StringComparison.Ordinal)))
        {
            return Math.Max(wordScore, ExactNameScore);
        }

        return compact.Length >= MinCompactQueryLength
            && knownAs.Any(name => name.Contains(compact, StringComparison.Ordinal))
                ? Math.Max(wordScore, PartOfNameScore)
                : wordScore;
    }

    private static int WordScore(CachedPoiEntry poi, PreparedSearchQuery query)
    {
        if (string.IsNullOrEmpty(query.LowerTrimmed))
        {
            return 0;
        }

        if (query.Tokens.Length == 0)
        {
            if (poi.LowerName.Contains(query.LowerTrimmed, StringComparison.Ordinal))
            {
                return 80;
            }

            if (poi.LowerCategory.Contains(query.LowerTrimmed, StringComparison.Ordinal))
            {
                return 40;
            }

            if (poi.LowerAddress.Contains(query.LowerTrimmed, StringComparison.Ordinal))
            {
                return 20;
            }

            return 0;
        }

        var nameMatchedCount = 0;
        var categoryOrTagMatchedCount = 0;
        var allExactWords = true;
        var allExactNameDiacritics = true;

        foreach (var token in query.Tokens)
        {
            var nameStrength = MatchToken(poi.NameLowerWords, poi.NameAsciiWords, token);
            var categoryStrength = MatchToken(poi.CategoryLowerWords, poi.CategoryAsciiWords, token);
            var tagStrength = MatchToken(poi.TagLowerWords, poi.TagAsciiWords, token);
            var addressStrength = MatchToken(poi.AddressLowerWords, poi.AddressAsciiWords, token);

            var bestStrength = Math.Max(
                Math.Max(nameStrength, categoryStrength),
                Math.Max(tagStrength, addressStrength));

            if (bestStrength == 0)
            {
                return 0;
            }

            if (bestStrength < 3)
            {
                allExactWords = false;
            }

            if (nameStrength > 0)
            {
                nameMatchedCount++;
                if (!HasExactLowerWord(poi.NameLowerWords, token.Lower))
                {
                    allExactNameDiacritics = false;
                }
            }
            else
            {
                allExactNameDiacritics = false;
            }

            if (categoryStrength > 0 || tagStrength > 0)
            {
                categoryOrTagMatchedCount++;
            }
        }

        int score;
        if (nameMatchedCount == query.Tokens.Length)
        {
            var phraseIndex = FindContiguousPhraseIndex(poi, query.Tokens);
            if (phraseIndex == 0)
            {
                score = 120;
            }
            else if (phraseIndex > 0)
            {
                score = 100;
            }
            else
            {
                score = 80;
            }

            score += Math.Max(0, 10 - poi.NameLowerWords.Length);
        }
        else if (nameMatchedCount > 0)
        {
            score = 55;
        }
        else if (categoryOrTagMatchedCount == query.Tokens.Length)
        {
            score = 40;
        }
        else if (categoryOrTagMatchedCount > 0)
        {
            score = 30;
        }
        else
        {
            score = 15;
        }

        if (allExactNameDiacritics)
        {
            score += 10;
        }

        if (allExactWords)
        {
            score += 5;
        }

        return score;
    }

    private static int MatchToken(string[] lowerWords, string[] asciiWords, SearchQueryToken token)
    {
        var words = token.HasDiacritics ? lowerWords : asciiWords;
        var needle = token.HasDiacritics ? token.Lower : token.Ascii;
        if (words.Length == 0 || string.IsNullOrEmpty(needle))
        {
            return 0;
        }

        var best = 0;
        foreach (var word in words)
        {
            if (string.Equals(word, needle, StringComparison.Ordinal))
            {
                return 3;
            }

            if (best < 2 && needle.Length >= 4 && word.StartsWith(needle, StringComparison.Ordinal))
            {
                best = 2;
            }
            else if (best < 1 && needle.Length >= 5 && word.Contains(needle, StringComparison.Ordinal))
            {
                best = 1;
            }
        }

        return best;
    }

    private static bool HasExactLowerWord(string[] lowerWords, string lowerToken)
    {
        foreach (var word in lowerWords)
        {
            if (string.Equals(word, lowerToken, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static int FindContiguousPhraseIndex(CachedPoiEntry poi, SearchQueryToken[] tokens)
    {
        var wordCount = poi.NameLowerWords.Length;
        if (tokens.Length == 0 || tokens.Length > wordCount)
        {
            return -1;
        }

        var maxStart = wordCount - tokens.Length;
        for (var start = 0; start <= maxStart; start++)
        {
            var matched = true;
            for (var offset = 0; offset < tokens.Length; offset++)
            {
                var token = tokens[offset];
                var word = token.HasDiacritics
                    ? poi.NameLowerWords[start + offset]
                    : poi.NameAsciiWords[start + offset];
                var needle = token.HasDiacritics ? token.Lower : token.Ascii;

                var tokenMatched = string.Equals(word, needle, StringComparison.Ordinal)
                    || (needle.Length >= 4 && word.StartsWith(needle, StringComparison.Ordinal));
                if (!tokenMatched)
                {
                    matched = false;
                    break;
                }
            }

            if (matched)
            {
                return start;
            }
        }

        return -1;
    }
}