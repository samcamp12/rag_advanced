using System.Globalization;
using System.Text.RegularExpressions;

namespace FinancialRag.Application.Documents;

public sealed record TickerCandidate(string Symbol, string? SecurityTitle);

/// <param name="Form">Form printed in the cover heading (10-K, 10-Q, 20-F, 6-K).</param>
/// <param name="PeriodEnd">From "For the fiscal year/quarterly period ended ..." on the cover.</param>
/// <param name="BodyPeriodEnd">Only for 6-K, whose cover has no period: the first "three months ended ..." style date in the text.</param>
/// <param name="RegistrantName">The name above "(Exact name of registrant ...)", as printed in this filing.</param>
/// <param name="PrimaryTicker">The single symbol of the common/ordinary shares, or null when absent or ambiguous.</param>
/// <param name="FiscalYearEndHint">The most frequent "year ended Month Day" in the text.</param>
public sealed record CoverPageMetadata(
    string? Form,
    DateOnly? PeriodEnd,
    DateOnly? BodyPeriodEnd,
    string? RegistrantName,
    IReadOnlyList<TickerCandidate> Tickers,
    string? PrimaryTicker,
    FiscalYearEnd? FiscalYearEndHint);

public static partial class CoverPageParser
{
    private const int CoverCharacters = 25_000;

    private const string MonthDay = @"(?<month>[A-Za-z]{3,9})\.?\s+(?<day>\d{1,2})";
    private static readonly string[] MonthNames = CultureInfo.InvariantCulture.DateTimeFormat.MonthNames[..12];
    private static readonly HashSet<string> NotSymbols = new(StringComparer.Ordinal) { "NONE", "NA", "NIL" };
    private static readonly string[] OrdinarySecurity = ["common", "ordinary", "class a"];
    private static readonly string[] OtherSecurity = ["warrant", "note", "debenture", "preferred", "unit", "right", "depositary"];

    [GeneratedRegex(@"^[#\s*]*FORM\s+(?<form>10-K|10-Q|20-F|6-K)\b(?!\s*/\s*A)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex FormPattern();

    [GeneratedRegex(@"(?:fiscal\s+year|quarterly\s+period|period)\s+ended\s*:?\s*" + MonthDay + @"\s*,?\s*(?<year>\d{4})", RegexOptions.IgnoreCase)]
    private static partial Regex CoverPeriodPattern();

    [GeneratedRegex(@"(?:three|six|nine|twelve)\s+months\s+ended\s+" + MonthDay + @"\s*,?\s*(?<year>\d{4})", RegexOptions.IgnoreCase)]
    private static partial Regex BodyPeriodPattern();

    [GeneratedRegex(@"years?\s+ended\s+" + MonthDay + @"\b", RegexOptions.IgnoreCase)]
    private static partial Regex FiscalYearEndPattern();

    [GeneratedRegex(@"^[A-Z][A-Z0-9.\-]{0,9}$")]
    private static partial Regex SymbolPattern();

    public static CoverPageMetadata Parse(string markdown)
    {
        var text = markdown ?? "";
        var cover = text.Length > CoverCharacters ? text[..CoverCharacters] : text;

        var formMatch = FormPattern().Match(cover);
        var form = formMatch.Success ? formMatch.Groups["form"].Value.ToUpperInvariant() : null;

        DateOnly? periodEnd = null;
        var periodMatch = CoverPeriodPattern().Match(cover);
        if (periodMatch.Success) periodEnd = ToDate(periodMatch);

        DateOnly? bodyPeriodEnd = null;
        if (form == "6-K" && periodEnd is null)
        {
            var bodyMatch = BodyPeriodPattern().Match(text);
            if (bodyMatch.Success) bodyPeriodEnd = ToDate(bodyMatch);
        }

        var tickers = ParseTickers(cover);
        return new CoverPageMetadata(
            form, periodEnd, bodyPeriodEnd, ParseRegistrant(cover), tickers, ChoosePrimary(tickers), ParseFiscalYearEnd(text));
    }

    private static DateOnly? ToDate(Match match)
    {
        var month = MonthNumber(match.Groups["month"].Value);
        if (month is null || !int.TryParse(match.Groups["day"].Value, out var day)
            || !int.TryParse(match.Groups["year"].Value, out var year) || year is < 1990 or > 2100)
            return null;
        return day >= 1 && day <= DateTime.DaysInMonth(year, month.Value) ? new DateOnly(year, month.Value, day) : null;
    }

    private static int? MonthNumber(string name)
    {
        for (var i = 0; i < MonthNames.Length; i++)
            if (MonthNames[i].StartsWith(name, StringComparison.OrdinalIgnoreCase)) return i + 1;
        return null;
    }

    private static FiscalYearEnd? ParseFiscalYearEnd(string text)
    {
        var counts = new Dictionary<FiscalYearEnd, int>();
        foreach (Match match in FiscalYearEndPattern().Matches(text))
        {
            var month = MonthNumber(match.Groups["month"].Value);
            if (month is null || !int.TryParse(match.Groups["day"].Value, out var day) || day < 1 || day > 31) continue;
            var key = new FiscalYearEnd(month.Value, day);
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        return counts.Count == 0 ? null : counts.MaxBy(kv => kv.Value).Key;
    }

    private static string? ParseRegistrant(string cover)
    {
        var lines = cover.Split('\n');
        var marker = Array.FindIndex(lines, l => l.Contains("exact name of registrant", StringComparison.OrdinalIgnoreCase));
        for (var i = marker - 1; i >= 0; i--)
        {
            var cleaned = lines[i].Trim().Trim('#', '*', ' ', '\t', '\r');
            if (cleaned.Length == 0 || cleaned.All(c => c is '_' or '-' or '=')) continue;
            return cleaned;
        }

        return null;
    }

    private static List<TickerCandidate> ParseTickers(string cover)
    {
        var lines = cover.Split('\n');
        var header = Array.FindIndex(lines, l => l.TrimStart().StartsWith('|') && l.Contains("trading symbol", StringComparison.OrdinalIgnoreCase));
        var result = new List<TickerCandidate>();
        if (header < 0) return result;

        var headerCells = SplitRow(lines[header]);
        var symbolColumn = headerCells.FindIndex(c => c.Contains("trading symbol", StringComparison.OrdinalIgnoreCase));
        var titleColumn = headerCells.FindIndex(c => c.Contains("title", StringComparison.OrdinalIgnoreCase));

        for (var i = header + 1; i < lines.Length && lines[i].TrimStart().StartsWith('|'); i++)
        {
            var cells = SplitRow(lines[i]);
            if (cells.All(c => c.Length == 0 || c.All(ch => ch is '-' or ':'))) continue;
            if (symbolColumn >= cells.Count) continue;

            var title = titleColumn >= 0 && titleColumn < cells.Count ? cells[titleColumn] : null;
            foreach (var token in cells[symbolColumn].Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
            {
                if (SymbolPattern().IsMatch(token) && !NotSymbols.Contains(token)) result.Add(new TickerCandidate(token, title));
            }
        }

        return result;
    }

    private static List<string> SplitRow(string line)
    {
        var cells = line.Trim().Trim('|').Split('|');
        return cells.Select(c => c.Replace("\u200B", "").Replace('\u00A0', ' ').Trim().Trim('*').Trim()).ToList();
    }

    private static string? ChoosePrimary(List<TickerCandidate> tickers)
    {
        var distinct = tickers.Select(t => t.Symbol).Distinct().ToList();
        if (distinct.Count == 1) return distinct[0];
        if (distinct.Count == 0) return null;

        var ordinary = tickers
            .Where(t => t.SecurityTitle is { } title
                && OrdinarySecurity.Any(k => title.Contains(k, StringComparison.OrdinalIgnoreCase))
                && !OtherSecurity.Any(k => title.Contains(k, StringComparison.OrdinalIgnoreCase)))
            .Select(t => t.Symbol).Distinct().ToList();
        return ordinary.Count == 1 ? ordinary[0] : null;
    }
}
