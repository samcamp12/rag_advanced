using FinancialRag.Domain.Abstractions;

namespace FinancialRag.Application.Ingestion;

/// <summary>Character span of one token in the tokenized text.</summary>
public readonly record struct TokenSpan(int Start, int End);

public interface ITextTokenizer
{
    IReadOnlyList<TokenSpan> Tokenize(string text);
    int CountTokens(string text) => Tokenize(text).Count;
}

public sealed record TextChunk(int Number, string? SectionPath, int? PageStart, int? PageEnd, string Text, int TokenCount);

/// <summary>Fixed-token chunker with overlap. Chunk text is a slice of the original text, never re-decoded.</summary>
public static class FixedTokenChunker
{
    public const string Strategy = "fixed_tokens";
    private const string Separator = "\n\n";

    public static IReadOnlyList<TextChunk> Chunk(
        ParsedDocument document, ITextTokenizer tokenizer, int chunkSize, int overlap)
    {
        if (chunkSize < 1) throw new ArgumentOutOfRangeException(nameof(chunkSize));
        if (overlap < 0 || overlap >= chunkSize) throw new ArgumentOutOfRangeException(nameof(overlap));

        var blocks = document.Blocks.Where(b => !string.IsNullOrWhiteSpace(b.Text)).ToList();
        if (blocks.Count == 0) return [];

        var starts = new List<int>(blocks.Count);
        var builder = new System.Text.StringBuilder();
        foreach (var block in blocks)
        {
            if (builder.Length > 0) builder.Append(Separator);
            starts.Add(builder.Length);
            builder.Append(block.Text);
        }

        var text = builder.ToString();
        var tokens = tokenizer.Tokenize(text);
        if (tokens.Count == 0) return [];

        var chunks = new List<TextChunk>();
        var step = chunkSize - overlap;
        for (var first = 0; first < tokens.Count; first += step)
        {
            var last = Math.Min(first + chunkSize, tokens.Count) - 1;
            var from = tokens[first].Start;
            var to = tokens[last].End;
            var slice = text[from..to].Trim();

            if (slice.Length > 0)
            {
                var startBlock = BlockIndexAt(starts, from);
                var endBlock = BlockIndexAt(starts, Math.Max(from, to - 1));
                var pages = blocks.Skip(startBlock).Take(endBlock - startBlock + 1).Select(b => b.Page).ToList();
                var pagesKnown = pages.All(p => p.HasValue);
                chunks.Add(new TextChunk(
                    chunks.Count,
                    blocks[startBlock].SectionPath,
                    pagesKnown ? pages.Min() : null,
                    pagesKnown ? pages.Max() : null,
                    slice,
                    last - first + 1));
            }

            if (last == tokens.Count - 1) break;
        }

        return chunks;
    }

    private static int BlockIndexAt(List<int> starts, int position)
    {
        var index = starts.BinarySearch(position);
        return index >= 0 ? index : ~index - 1;
    }
}
