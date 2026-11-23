using System.Text.RegularExpressions;
using FinancialRag.Domain.Abstractions;

namespace FinancialRag.Application.Rag;

/// <summary>Reranks the scoped vector candidate pool using query terms in source text.</summary>
public static partial class QueryReranker
{
    public const string Strategy = "vector_with_bm25_rerank";
    private const double RankConstant = 60;
    private static readonly HashSet<string> StopWords = new[] {
        "a", "an", "the", "what", "which", "is", "are", "was", "were", "do", "does", "did",
        "of", "to", "for", "in", "on", "at", "by", "with", "from", "and", "or", "it", "its", "s",
        "why", "how", "compare", "using", "same", "while", "each", "point", "status", "reporting",
        "report", "annual", "filed", "fiscal", "year", "million", "billion", "figure", "present"
    }.Select(Normalize).ToHashSet(StringComparer.Ordinal);

    public static string[] Keywords(string query) => Terms(query).Where(t => !StopWords.Contains(t)).Distinct().ToArray();

    public static IReadOnlyList<RetrievalHit> Rank(IReadOnlyList<RetrievalHit> hits, string query, bool focused = false)
    {
        var candidates = hits.DistinctBy(h => h.ChunkId).ToArray();
        var terms = focused ? Keywords(query) : Terms(query).Distinct().ToArray();
        if (candidates.Length < 2 || terms.Length == 0) return candidates;

        // Metadata is deliberately excluded: a fixed chunk can cross section boundaries.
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
        return Enumerable.Range(0, candidates.Length)
            .OrderByDescending(i => 1 / (RankConstant + i + 1) + 2 / (RankConstant + lexicalRanks[i]))
            .ThenBy(i => i)
            .Select(i => candidates[i] with { SelectionReason = "query_bm25_rrf" }).ToArray();
    }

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
