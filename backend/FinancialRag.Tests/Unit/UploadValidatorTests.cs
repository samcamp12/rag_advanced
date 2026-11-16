using System.Text;
using FinancialRag.Application.Documents;
using FinancialRag.Application.Ingestion;
using FinancialRag.Domain.Entities;

namespace FinancialRag.Tests.Unit;

public class UploadValidatorTests
{
    private static byte[] Bytes(string s) => Encoding.UTF8.GetBytes(s);

    [Theory]
    [InlineData("..\\..\\evil.md", "evil.md")]
    [InlineData("/etc/passwd.md", "passwd.md")]
    [InlineData("C:\\temp\\10-K 2024.md", "10-K 2024.md")]
    [InlineData("", "upload.md")]
    [InlineData("...", "upload.md")]
    public void Filename_is_reduced_to_a_safe_leaf_name(string input, string expected)
    {
        Assert.Equal(expected, UploadValidator.SanitizeFilename(input));
    }

    [Fact]
    public void Filename_control_characters_and_length_are_handled()
    {
        var result = UploadValidator.SanitizeFilename("a\u0000b\n" + new string('x', 400) + ".md");

        Assert.DoesNotContain('\0', result);
        Assert.True(result.Length <= 200);
    }

    [Theory]
    [InlineData("notes.md")]
    [InlineData("NOTES.MARKDOWN")]
    public void Markdown_extensions_accepted_case_insensitively(string name)
    {
        Assert.Null(UploadValidator.ValidateMarkdownFile(name, Bytes("# Hi"), 1000));
    }

    [Theory]
    [InlineData("report.pdf")]
    [InlineData("report.txt")]
    [InlineData("report")]
    [InlineData("report.md.exe")]
    public void Other_extensions_rejected(string name)
    {
        Assert.Contains("Markdown", UploadValidator.ValidateMarkdownFile(name, Bytes("# Hi"), 1000));
    }

    [Fact]
    public void Empty_oversize_binary_and_invalid_utf8_rejected()
    {
        Assert.NotNull(UploadValidator.ValidateMarkdownFile("a.md", [], 1000));
        Assert.Contains("maximum size", UploadValidator.ValidateMarkdownFile("a.md", Bytes(new string('a', 11)), 10));
        Assert.Contains("binary", UploadValidator.ValidateMarkdownFile("a.md", [0x25, 0x50, 0x00, 0x46], 1000));
        Assert.Contains("UTF-8", UploadValidator.ValidateMarkdownFile("a.md", [0xFF, 0xFE, 0xFA], 1000));
        Assert.NotNull(UploadValidator.ValidateMarkdownFile("a.md", Bytes("  \n\t"), 1000));
    }

    [Fact]
    public void Utf8_bom_and_non_ascii_text_accepted()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Bytes("# Überblick — 売上")).ToArray();

        Assert.Null(UploadValidator.ValidateMarkdownFile("a.md", bytes, 1000));
    }

    [Fact]
    public void Metadata_normalizes_valid_input()
    {
        var result = UploadValidator.ValidateMetadata(new UploadMetadata(
            " crcl ", null, null, "10-q", 2025, new DateOnly(2025, 6, 30), "https://www.sec.gov/x"));

        Assert.True(result.IsValid);
        Assert.Equal("CRCL", result.Value!.Ticker);
        Assert.Equal(FilingType.TenQ, result.Value.FilingType);
    }

    [Fact]
    public void Filing_type_is_null_when_not_provided_so_it_can_be_detected()
    {
        var result = UploadValidator.ValidateMetadata(new UploadMetadata("BE", null, null, null, null, null, null));

        Assert.Null(result.Value!.FilingType);
    }

    [Theory]
    [InlineData("20-F", FilingType.TwentyF)]
    [InlineData("6-k", FilingType.SixK)]
    public void Foreign_private_issuer_forms_are_accepted(string value, FilingType expected)
    {
        var result = UploadValidator.ValidateMetadata(new UploadMetadata(null, null, null, value, null, null, null));

        Assert.Equal(expected, result.Value!.FilingType);
        Assert.Null(result.Value.Ticker);
    }

    [Fact]
    public void Metadata_reports_every_invalid_field()
    {
        var result = UploadValidator.ValidateMetadata(new UploadMetadata("1 bad!", null, null, "8-K", 1800, null, "javascript:alert(1)"));

        Assert.False(result.IsValid);
        Assert.Equal(["filingType", "fiscalYear", "sourceUrl", "ticker"], result.Errors.Keys.Order().ToArray());
    }
}

public class IngestionOptionsValidatorTests
{
    [Fact]
    public void Defaults_match_the_plan_and_validate()
    {
        var options = new IngestionOptions();

        Assert.Equal(600, options.ChunkSizeTokens);
        Assert.Equal(100, options.ChunkOverlapTokens);
        Assert.True(new IngestionOptionsValidator().Validate(null, options).Succeeded);
    }

    [Fact]
    public void Overlap_must_be_smaller_than_chunk_size()
    {
        var result = new IngestionOptionsValidator().Validate(null, new IngestionOptions { ChunkSizeTokens = 100, ChunkOverlapTokens = 100 });

        Assert.True(result.Failed);
    }
}
