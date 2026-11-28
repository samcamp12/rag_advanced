using System.Text.RegularExpressions;
using FinancialRag.Domain.Abstractions;

namespace FinancialRag.Application.Rag;

/// <summary>Reranks hybrid candidates using source text and preserves requested financial-period coverage.</summary>
public static partial class QueryReranker
{
    public const string Strategy = "hybrid_with_financial_evidence_rerank";
    private const double RankConstant = 60;
    private static readonly HashSet<string> StopWords = new[] {
        "a", "an", "the", "what", "which", "is", "are", "was", "were", "do", "does", "did",
        "of", "to", "for", "in", "on", "at", "by", "with", "from", "and", "or", "it", "its", "s",
        "why", "how", "compare", "using", "same", "while", "each", "point", "status", "reporting",
        "report", "annual", "filed", "fiscal", "year", "million", "billion", "figure", "present"
    }.Select(Normalize).ToHashSet(StringComparer.Ordinal);

    public static string[] Keywords(string query) => Terms(query).Where(t => !StopWords.Contains(t)).Distinct().ToArray();

    public static IReadOnlyList<RetrievalHit> Rank(IReadOnlyList<RetrievalHit> hits, string query)
    {
        var candidates = hits.DistinctBy(h => h.ChunkId).ToArray();
        var terms = Keywords(query);
        if (candidates.Length < 2 || terms.Length == 0) return candidates;

        // Section metadata is excluded from BM25: a fixed chunk can cross section boundaries.
        var documents = candidates.Select(h => Terms(h.Text)).ToArray();
        var averageLength = documents.Average(d => d.Length);
        if (averageLength == 0) return candidates;
        var scores = new double[candidates.Length];
        foreach (var term in terms)
        {
            var frequencies = documents.Select(d => d.Count(t => t == term)).ToArray();
            var documentFrequency = frequencies.Count(f => f > 0);
            var idf = Math.Log(1 + (candidates.Length - documentFrequency + 0.5) / (documentFrequency + 0.5));
            for (var i = 0; i < candidates.Length; i++)
            {
                var frequency = frequencies[i];
                scores[i] += idf * frequency * 2.2
                    / (frequency + 1.2 * (0.25 + 0.75 * documents[i].Length / averageLength));
            }
        }
        if (scores.All(s => s == 0)) return candidates;

        var lexicalRanks = Enumerable.Range(0, candidates.Length)
            .OrderByDescending(i => scores[i]).ThenBy(i => i)
            .Select((index, rank) => (index, rank: rank + 1)).ToDictionary(r => r.index, r => r.rank);
        // Reciprocal-rank fusion avoids blending incompatible cosine/BM25 score scales.
        // Give lexical specificity twice the weight of vector rank within this candidate pool.
        var ranked = Enumerable.Range(0, candidates.Length)
            .OrderByDescending(i => EvidencePriority(candidates[i], query))
            .ThenByDescending(i => 1 / (RankConstant + i + 1) + 2 / (RankConstant + lexicalRanks[i]))
            .ThenBy(i => i)
            .Select(i => candidates[i] with { SelectionReason = EvidencePriority(candidates[i], query) > 0
                ? FirstTrading().IsMatch(query) ? "first_trading_evidence" : "financial_amount_row"
                : "query_bm25_rrf" }).ToArray();
        return CoverRequestedPeriods(ranked, query);
    }

    // Prefer the requested dollar row to a similar-looking margin table. Metadata
    // can prioritize a report's fiscal period, but never supplies financial values.
    private static int EvidencePriority(RetrievalHit hit, string query)
    {
        if (FirstTrading().IsMatch(query))
            return Regex.IsMatch(hit.Text, @"\bbegan trading\b", RegexOptions.IgnoreCase) ? 10 : 0;
        var metric = Metric(query);
        if (metric is null || !HasDollarRow(hit.Text, metric)) return 0;
        var priority = 10;
        var years = Years().Matches(query).Select(m => m.Value).Distinct().ToArray();
        if (years.Any(y => HasFiscalPeriod(hit, y))) priority += 2;
        var quarters = Quarters().Matches(query).Select(m => m.Groups[1].Value).Distinct().ToArray();
        if (quarters.Any(q => years.Any(y => HasFiscalPeriod(hit, y, q)))) priority += 2;
        return priority;
    }

    private static IReadOnlyList<RetrievalHit> CoverRequestedPeriods(RetrievalHit[] ranked, string query)
    {
        var metric = Metric(query);
        if (metric is null) return ranked;
        var years = Years().Matches(query).Select(m => m.Value).Distinct().ToArray();
        var quarters = Quarters().Matches(query).Select(m => m.Groups[1].Value).Distinct().ToArray();
        var anchors = new List<RetrievalHit>();
        // Keep at least one monetary row per requested quarter before filling the
        // context. This uses stored fiscal metadata, not a calendar-quarter guess.
        if (quarters.Length > 1 && years.Length == 1)
            foreach (var quarter in quarters)
                Add(h => HasFiscalPeriod(h, years[0], quarter));
        if (Regex.IsMatch(query, @"\b(?:full[ -]year|annual)\b", RegexOptions.IgnoreCase))
            foreach (var year in years)
                Add(h => HasFiscalPeriod(h, year) && Regex.IsMatch(h.ContextHeader ?? "", @"\b(?:10-K|20-F)\b"));
        if (Regex.IsMatch(query, @"\bnine[ -]months?\b", RegexOptions.IgnoreCase))
            Add(h => Regex.IsMatch(h.Text, @"\bnine months ended\b", RegexOptions.IgnoreCase)
                && years.Any(y => HasFiscalPeriod(h, y)));
        return anchors.Concat(ranked).DistinctBy(h => h.ChunkId).ToArray();

        void Add(Func<RetrievalHit, bool> matches)
        {
            var hit = ranked.FirstOrDefault(h => HasDollarRow(h.Text, metric) && matches(h));
            if (hit is not null) anchors.Add(hit with { SelectionReason = "requested_period_coverage" });
        }
    }

    private static bool HasFiscalPeriod(RetrievalHit hit, string year, string? quarter = null) =>
        Regex.IsMatch(hit.ContextHeader ?? "", quarter is null
            ? $@"\bFY{year}\b" : $@"\bQ{quarter} FY{year}\b", RegexOptions.IgnoreCase);

    private static string? Metric(string query)
    {
        if (Regex.IsMatch(query, @"\b(?:why|explain|causes?|drivers?|margins?)\b", RegexOptions.IgnoreCase)) return null;
        if (Regex.IsMatch(query, @"\bnet (?:income|loss(?:es)?)\b", RegexOptions.IgnoreCase))
            return @"(?:consolidated )?net (?:income|loss)(?:\s*\(loss\))?";
        if (!Regex.IsMatch(query, @"\brevenues?\b", RegexOptions.IgnoreCase)) return null;
        var ads = Regex.IsMatch(query, @"\b(?:advertising|ads)\b", RegexOptions.IgnoreCase);
        var other = Regex.IsMatch(query, @"\bother\b", RegexOptions.IgnoreCase);
        return ads && other ? @"(?:(?:total|advertising|other) )?revenues?"
            : ads ? @"advertising revenues?" : other ? @"other revenues?" : @"(?:total )?revenues?";
    }

    private static bool HasDollarRow(string text, string metric) =>
        Regex.IsMatch(text, @"(?im)^\|\s*" + metric + @"\s*\|\s*\$\s*[-(\d]");

    [GeneratedRegex(@"\b(?:first trad(?:e|ing)|began trading|begin trading)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FirstTrading();

    [GeneratedRegex(@"\bQ([1-4])\b", RegexOptions.IgnoreCase)]
    private static partial Regex Quarters();

    [GeneratedRegex(@"(?<!\d)(?:19|20|21)\d{2}(?!\d)")]
    private static partial Regex Years();

    private static string[] Terms(string text) => Word().Matches(text.ToLowerInvariant())
        .Select(m => Normalize(m.Value)).ToArray();

    private static string Normalize(string word)
    {
        // Conservative inflections, including retain/retained and business/businesses.
        if (word.Length > 5 && word.EndsWith("sses", StringComparison.Ordinal)) return word[..^2];
        if (word.Length > 4 && word.EndsWith("ed", StringComparison.Ordinal)) return word[..^2];
        if (word.Length > 3 && word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal)) return word[..^1];
        return word;
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+(?:\.[\p{L}\p{N}]+)*")]
    private static partial Regex Word();
}
