using System.Text;
using System.Text.RegularExpressions;
using FinancialRag.Domain.Entities;

namespace FinancialRag.Application.Documents;

public sealed record UploadMetadata(
    string? Ticker,
    string? CompanyName,
    string? Title,
    string? FilingType,
    int? FiscalYear,
    DateOnly? PeriodEnd,
    string? SourceUrl,
    DateOnly? FilingDate = null);

/// <summary>User-supplied values after validation; null means "not provided, detect it from the file".</summary>
public sealed record ValidatedMetadata(
    string? Ticker,
    string? CompanyName,
    string? Title,
    FilingType? FilingType,
    int? FiscalYear,
    DateOnly? PeriodEnd,
    string? SourceUrl,
    DateOnly? FilingDate = null);

public sealed record ValidationOutcome<T>(T? Value, IReadOnlyDictionary<string, string[]> Errors)
{
    public bool IsValid => Errors.Count == 0;
}

public static partial class UploadValidator
{
    public static readonly string[] AllowedExtensions = [".md", ".markdown"];
    public const string MarkdownContentType = "text/markdown";

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9.\-]{0,15}$")]
    private static partial Regex TickerPattern();

    public static string SanitizeFilename(string? filename)
    {
        var name = Path.GetFileName((filename ?? "").Replace('\\', '/'));
        var cleaned = new string(name.Where(c => !char.IsControl(c) && !Path.GetInvalidFileNameChars().Contains(c)).ToArray()).Trim(' ', '.');
        if (cleaned.Length > 200) cleaned = cleaned[^200..];
        return cleaned.Length == 0 ? "upload.md" : cleaned;
    }

    /// <summary>Checks extension, size, UTF-8 validity and the absence of NUL bytes (binary files).</summary>
    public static string? ValidateMarkdownFile(string sanitizedFilename, byte[] content, long maxBytes)
    {
        var extension = Path.GetExtension(sanitizedFilename).ToLowerInvariant();
        if (!AllowedExtensions.Contains(extension))
            return $"Only Markdown files ({string.Join(", ", AllowedExtensions)}) are supported.";
        if (content.Length == 0) return "The file is empty.";
        if (content.Length > maxBytes) return $"The file exceeds the maximum size of {maxBytes} bytes.";
        if (Array.IndexOf(content, (byte)0) >= 0) return "The file looks binary (contains NUL bytes), not Markdown text.";

        try
        {
            var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(content);
            if (string.IsNullOrWhiteSpace(text)) return "The file contains no text.";
        }
        catch (DecoderFallbackException)
        {
            return "The file is not valid UTF-8.";
        }

        return null;
    }

    public static ValidationOutcome<ValidatedMetadata> ValidateMetadata(UploadMetadata m)
    {
        var errors = new Dictionary<string, string[]>();

        var ticker = m.Ticker?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(ticker) && !TickerPattern().IsMatch(ticker))
            errors["ticker"] = ["A ticker such as CRCL may contain letters, digits, '.', '-' (max 16 characters)."];

        FilingType? filingType = null;
        if (!string.IsNullOrWhiteSpace(m.FilingType))
        {
            if (TryParseFilingType(m.FilingType, out var parsed)) filingType = parsed;
            else errors["filingType"] = ["filingType must be one of 10-K, 10-Q, 20-F, 6-K, OTHER."];
        }

        if (m.FiscalYear is < 1990 or > 2100)
            errors["fiscalYear"] = ["fiscalYear must be between 1990 and 2100."];

        if (m.Title is { Length: > 300 })
            errors["title"] = ["title must be at most 300 characters."];

        if (m.CompanyName is { Length: > 200 })
            errors["companyName"] = ["companyName must be at most 200 characters."];

        string? sourceUrl = null;
        if (!string.IsNullOrWhiteSpace(m.SourceUrl))
        {
            sourceUrl = m.SourceUrl.Trim();
            if (sourceUrl.Length > 2000 || !Uri.TryCreate(sourceUrl, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https"))
                errors["sourceUrl"] = ["sourceUrl must be an absolute http(s) URL."];
        }

        if (errors.Count > 0) return new(null, errors);

        return new(new ValidatedMetadata(
            string.IsNullOrEmpty(ticker) ? null : ticker,
            string.IsNullOrWhiteSpace(m.CompanyName) ? null : m.CompanyName.Trim(),
            string.IsNullOrWhiteSpace(m.Title) ? null : m.Title.Trim(),
            filingType,
            m.FiscalYear,
            m.PeriodEnd,
            sourceUrl,
            m.FilingDate), errors);
    }

    public static bool TryParseFilingType(string value, out FilingType type)
    {
        switch (value.Trim().ToUpperInvariant())
        {
            case "10-K": type = FilingType.TenK; return true;
            case "10-Q": type = FilingType.TenQ; return true;
            case "20-F": type = FilingType.TwentyF; return true;
            case "6-K": type = FilingType.SixK; return true;
            case "OTHER": type = FilingType.Other; return true;
            default: type = FilingType.Other; return false;
        }
    }

    public static FilingType ParseFilingType(string value) =>
        TryParseFilingType(value, out var type) ? type : FilingType.Other;

    public static string FilingTypeToString(FilingType type) => type switch
    {
        FilingType.TenK => "10-K",
        FilingType.TenQ => "10-Q",
        FilingType.TwentyF => "20-F",
        FilingType.SixK => "6-K",
        _ => "OTHER",
    };
}
