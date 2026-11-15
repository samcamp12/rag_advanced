using System.Text.RegularExpressions;
using FinancialRag.Application.Ingestion;
using FinancialRag.Domain.Abstractions;
using FinancialRag.Infrastructure.Ingestion;

namespace FinancialRag.Tests.Unit;

public partial class ChunkerTests
{
    [GeneratedRegex(@"\S+")]
    private static partial Regex Word();

    private sealed class WordTokenizer : ITextTokenizer
    {
        public IReadOnlyList<TokenSpan> Tokenize(string text) =>
            Word().Matches(text).Select(m => new TokenSpan(m.Index, m.Index + m.Length)).ToList();
    }

    private static ParsedDocument Doc(params ParsedBlock[] blocks) => new(0, blocks);

    private static ParsedBlock Text(string text, string? section = null, int? page = null) =>
        new(ParsedBlockKind.Text, text, page, section);

    private static string Words(int count, string prefix = "w") => string.Join(' ', Enumerable.Range(0, count).Select(i => $"{prefix}{i}"));

    [Fact]
    public void Splits_with_configured_overlap()
    {
        var chunks = FixedTokenChunker.Chunk(Doc(Text(Words(25))), new WordTokenizer(), chunkSize: 10, overlap: 3);

        Assert.Equal([10, 10, 10, 4], chunks.Select(c => c.TokenCount).ToArray());
        Assert.Equal(["w0", "w7", "w14", "w21"], chunks.Select(c => c.Text.Split(' ')[0]).ToArray());
        Assert.Equal(Enumerable.Range(0, chunks.Count), chunks.Select(c => c.Number));
        // The last 3 words of one chunk begin the next.
        Assert.EndsWith("w7 w8 w9", chunks[0].Text);
        Assert.StartsWith("w7 w8 w9", chunks[1].Text);
    }

    [Fact]
    public void Covers_every_word_exactly_through_overlaps()
    {
        var chunks = FixedTokenChunker.Chunk(Doc(Text(Words(97))), new WordTokenizer(), 20, 5);

        var seen = chunks.SelectMany(c => c.Text.Split(' ')).ToHashSet();
        Assert.Equal(97, seen.Count);
    }

    [Fact]
    public void Short_document_is_a_single_chunk()
    {
        var chunks = FixedTokenChunker.Chunk(Doc(Text("just a few words")), new WordTokenizer(), 600, 100);

        var chunk = Assert.Single(chunks);
        Assert.Equal(4, chunk.TokenCount);
    }

    [Fact]
    public void Empty_document_yields_no_chunks()
    {
        Assert.Empty(FixedTokenChunker.Chunk(Doc(), new WordTokenizer(), 10, 2));
        Assert.Empty(FixedTokenChunker.Chunk(Doc(Text("   ")), new WordTokenizer(), 10, 2));
    }

    [Fact]
    public void Section_path_comes_from_the_block_where_the_chunk_starts()
    {
        var doc = Doc(Text(Words(10, "a"), "Intro"), Text(Words(10, "b"), "Risks"));

        var chunks = FixedTokenChunker.Chunk(doc, new WordTokenizer(), 10, 0);

        Assert.Equal(new List<string?> { "Intro", "Risks" }, chunks.Select(c => c.SectionPath).ToList());
    }

    [Fact]
    public void Pages_are_null_when_any_covered_block_has_unknown_page()
    {
        var doc = Doc(Text(Words(5, "a"), page: 3), Text(Words(5, "b"), page: null));

        var chunk = Assert.Single(FixedTokenChunker.Chunk(doc, new WordTokenizer(), 20, 0));

        Assert.Null(chunk.PageStart);
        Assert.Null(chunk.PageEnd);
    }

    [Fact]
    public void Page_range_spans_covered_blocks_when_all_pages_known()
    {
        var doc = Doc(Text(Words(5, "a"), page: 3), Text(Words(5, "b"), page: 4));

        var chunk = Assert.Single(FixedTokenChunker.Chunk(doc, new WordTokenizer(), 20, 0));

        Assert.Equal(3, chunk.PageStart);
        Assert.Equal(4, chunk.PageEnd);
    }

    [Fact]
    public void Invalid_overlap_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => FixedTokenChunker.Chunk(Doc(Text("x")), new WordTokenizer(), 10, 10));
    }

    [Fact]
    public void Tiktoken_spans_are_monotonic_and_slice_the_original_text()
    {
        var text = "Revenue grew 12.5% — the “best” quarter ever. 売上 increased.\n\n| a | b |";
        var spans = new TiktokenTextTokenizer().Tokenize(text);

        Assert.NotEmpty(spans);
        var previousEnd = 0;
        foreach (var span in spans)
        {
            Assert.True(span.Start >= previousEnd && span.End > span.Start && span.End <= text.Length);
            previousEnd = span.End;
        }
    }

    [Fact]
    public void Real_tokenizer_produces_chunks_of_at_most_the_requested_size()
    {
        var chunks = FixedTokenChunker.Chunk(Doc(Text(Words(2000))), new TiktokenTextTokenizer(), 600, 100);

        Assert.True(chunks.Count > 3);
        Assert.All(chunks, c => Assert.InRange(c.TokenCount, 1, 600));
    }
}
