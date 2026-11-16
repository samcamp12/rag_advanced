using System.Globalization;
using FinancialRag.Application.Documents;
using FinancialRag.Domain.Entities;

namespace FinancialRag.Application.Ingestion;

/// <summary>Company, filing and period facts prepended to every chunk before it is embedded and keyword-indexed.</summary>
public sealed record ContextHeaderInfo(
    string? CompanyName,
    string? Ticker,
    string? CompanyNameAsFiled,
    string? TickerAsFiled,
    FilingType FilingType,
    DateOnly? PeriodEnd,
    int? FiscalYear,
    int? FiscalQuarter,
    DateOnly? FilingDate);

/// <summary>
/// Without this header the Q2 and Q3 chunks of one company look almost identical to an embedding model.
/// Bump <see cref="Version"/> whenever the format changes: it is part of the index profile, so old and new indexes stay distinct.
/// </summary>
public static class ContextHeader
{
    public const string Version = "ctx1";

    public static string Build(ContextHeaderInfo info, string? sectionPath)
    {
        var parts = new List<string>();

        var company = info.CompanyName ?? info.CompanyNameAsFiled;
        if (company is not null)
        {
            var asFiled = new List<string>();
            if (info.CompanyNameAsFiled is { } name && !CompanyNames.AreSame(name, info.CompanyName)) asFiled.Add(name);
            if (info.TickerAsFiled is { } symbol && !string.Equals(symbol, info.Ticker, StringComparison.OrdinalIgnoreCase)) asFiled.Add(symbol);
            var ticker = info.Ticker is null ? "" : $" ({info.Ticker}{(asFiled.Count > 0 ? "; filed as " + string.Join(", ", asFiled) : "")})";
            parts.Add(company + ticker);
        }

        parts.Add(UploadValidator.FilingTypeToString(info.FilingType));

        if (info.PeriodEnd is { } period)
        {
            var label = info.FilingType switch
            {
                FilingType.TenK or FilingType.TwentyF => "Fiscal year ended",
                FilingType.TenQ => "Quarter ended",
                _ => "Period ended",
            };
            var fiscal = info.FiscalYear is null
                ? ""
                : info.FiscalQuarter is null ? $" (FY{info.FiscalYear})" : $" (Q{info.FiscalQuarter} FY{info.FiscalYear})";
            parts.Add($"{label} {Iso(period)}{fiscal}");
        }

        if (info.FilingDate is { } filed) parts.Add($"Filed {Iso(filed)}");
        if (!string.IsNullOrWhiteSpace(sectionPath)) parts.Add($"Section: {sectionPath}");

        return string.Join(" | ", parts);
    }

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
