using FinancialRag.Application.Ingestion;
using FinancialRag.Domain.Abstractions;

namespace FinancialRag.Tests.Unit;

public class MarkdownParserTests
{
    [Fact]
    public void Headings_build_section_path_and_pop_deeper_levels()
    {
        var doc = MarkdownDocumentParser.Parse("""
            # Report
            Intro text.

            ## Risk Factors
            Risk paragraph.

            ### Liquidity
            Liquidity paragraph.

            ## Results
            Results paragraph.
            """);

        var paths = doc.Blocks.Where(b => b.Kind == ParsedBlockKind.Text).Select(b => b.SectionPath).ToList();
        Assert.Equal(new List<string?> { "Report", "Report > Risk Factors", "Report > Risk Factors > Liquidity", "Report > Results" }, paths);
    }

    [Fact]
    public void Pages_are_always_unknown_for_markdown()
    {
        var doc = MarkdownDocumentParser.Parse("# A\ntext");

        Assert.Equal(0, doc.PageCount);
        Assert.All(doc.Blocks, b => Assert.Null(b.Page));
    }

    [Fact]
    public void Pipe_tables_stay_in_one_block()
    {
        var doc = MarkdownDocumentParser.Parse("Before\n| a | b |\n|---|---|\n| 1 | 2 |\nAfter");

        var table = Assert.Single(doc.Blocks, b => b.Kind == ParsedBlockKind.Table);
        Assert.Contains("| 1 | 2 |", table.Text);
        Assert.Equal(3, doc.Blocks.Count);
    }

    [Fact]
    public void Hash_lines_inside_code_fences_are_not_headings()
    {
        var doc = MarkdownDocumentParser.Parse("# Real\n```\n# not a heading\n```\nAfter");

        Assert.Single(doc.Blocks, b => b.Kind == ParsedBlockKind.Heading);
        Assert.All(doc.Blocks, b => Assert.Equal("Real", b.SectionPath));
    }

    [Fact]
    public void Hashtag_without_space_is_text_and_crlf_is_handled()
    {
        var doc = MarkdownDocumentParser.Parse("#hashtag\r\n\r\n# Title\r\nBody");

        Assert.Equal(ParsedBlockKind.Text, doc.Blocks[0].Kind);
        Assert.Equal("Title", doc.Blocks[1].Text);
        Assert.Equal("Body", doc.Blocks[2].Text);
    }

    [Fact]
    public void Empty_input_yields_no_blocks()
    {
        Assert.Empty(MarkdownDocumentParser.Parse("  \n\n").Blocks);
    }
}
