using FinancialRag.Application.Ingestion;
using Microsoft.ML.Tokenizers;

namespace FinancialRag.Infrastructure.Ingestion;

/// <summary>cl100k_base tokenizer (used by text-embedding-3-*). Works offline via the bundled vocabulary.</summary>
public sealed class TiktokenTextTokenizer : ITextTokenizer
{
    private readonly Tokenizer _tokenizer = TiktokenTokenizer.CreateForModel("gpt-4");
    public int CountTokens(string text) => _tokenizer.CountTokens(text);

    public IReadOnlyList<TokenSpan> Tokenize(string text)
    {
        var tokens = _tokenizer.EncodeToTokens(text, out _);
        var spans = new List<TokenSpan>(tokens.Count);
        var cursor = 0;

        foreach (var token in tokens)
        {
            var start = token.Offset.Start.Value;
            var end = token.Offset.End.Value;

            // Multi-byte characters can split across tokens and yield empty or overlapping offsets; keep spans monotonic.
            start = Math.Max(start, cursor);
            end = Math.Clamp(Math.Max(end, start), start, text.Length);
            if (end == start) continue;

            spans.Add(new TokenSpan(start, end));
            cursor = end;
        }

        return spans;
    }
}
