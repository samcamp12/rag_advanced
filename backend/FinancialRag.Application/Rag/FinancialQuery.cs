using System.Globalization;
using System.Text.RegularExpressions;
using FinancialRag.Application.Documents;

namespace FinancialRag.Application.Rag;

/// <summary>Extract explicit scope and focused search terms without inventing missing constraints.</summary>
public static partial class FinancialQuery
{
    // Do not infer a filing date from a fiscal year, or silently choose one date in a comparison.
    public static DateOnly? FilingDate(string question)
    {
        var dates = CalendarDate().Matches(question);
        if (dates.Count != 1) return null;
        var filed = FiledOn().Match(question);
        if (!filed.Success) return null;
        return DateOnly.TryParseExact(filed.Groups[1].Value,
            ["MMMM d, yyyy", "MMMM dd, yyyy", "yyyy-MM-dd"], CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) ? date : null;
    }

    private static readonly HashSet<string> Filler = new(StringComparer.OrdinalIgnoreCase) {
        "a", "an", "the", "what", "which", "is", "are", "was", "were", "do", "does", "did",
        "please", "tell", "me", "about", "of", "to", "for", "in", "on", "at", "by", "with", "according",
        "report", "filed", "show", "shows", "described"
    };

    public static QueryAnalysis Analyze(AskRequest request, IReadOnlyList<SearchCompany> companies)
    {
        var warnings = new List<string>();
        var question = request.Question;
        var date = FilingDate(question);
        var working = date is null ? question : FiledOn().Replace(question, " ");
        var months = FiledIn().Matches(question).Select(m => DateOnly.TryParseExact(m.Groups[1].Value,
                "MMMM yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month) ? (DateOnly?)month : null)
            .Where(m => m.HasValue).Select(m => m!.Value).Distinct().ToArray();
        if (months.Length > 0) working = FiledIn().Replace(working, " ");
        var fiscalMatches = FiscalYear().Matches(question);
        var years = Year().Matches(FiscalYear().Replace(working, "$1"))
            .Select(m => m.Value).Distinct().ToArray();
        // A fiscal period being compared can appear in multiple filings with different fiscal years.
        int? inferredYear = fiscalMatches.Count > 0 && years.Length == 1 && months.Length <= 1
            ? int.Parse(fiscalMatches[0].Groups[1].Value, CultureInfo.InvariantCulture) : null;
        if (fiscalMatches.Count > 0 && inferredYear is null)
            warnings.Add("Multiple periods or filings were mentioned; no single fiscal year was inferred.");
        var year = request.FiscalYear ?? inferredYear;
        if (request.FiscalYear is not null && inferredYear is not null && request.FiscalYear != inferredYear)
            warnings.Add("The explicit fiscal-year filter takes precedence over the year in the question.");
        if (inferredYear is not null && inferredYear == year) working = FiscalYear().Replace(working, " ");

        var matched = companies.Where(c => Aliases(c).Any(a => AliasRegex(a.Value, a.IsTicker).IsMatch(question))).ToArray();
        var explicitTicker = request.Ticker?.Trim();
        var explicitMatches = string.IsNullOrWhiteSpace(explicitTicker) ? [] : companies.Where(c =>
            c.Ticker.Equals(explicitTicker, StringComparison.OrdinalIgnoreCase)
            || c.Tickers.Contains(explicitTicker, StringComparer.OrdinalIgnoreCase)).ToArray();
        var explicitCompany = explicitMatches.Length == 1 ? explicitMatches[0] : null;
        var ticker = !string.IsNullOrWhiteSpace(explicitTicker) ? explicitCompany?.Ticker ?? explicitTicker.ToUpperInvariant()
            : matched.Length == 1 ? matched[0].Ticker : null;
        if (matched.Length > 1 && string.IsNullOrWhiteSpace(explicitTicker))
            warnings.Add("Multiple companies were mentioned; no single company was inferred.");
        if (matched.Length == 1 && ticker is not null && !ticker.Equals(matched[0].Ticker, StringComparison.OrdinalIgnoreCase))
            warnings.Add("The explicit company filter takes precedence over the company in the question.");
        // Remove a company from search text only when its identity is represented by the effective filter.
        if (matched.Length == 1 && matched[0].Ticker.Equals(ticker, StringComparison.OrdinalIgnoreCase))
            foreach (var alias in Aliases(matched[0]).OrderByDescending(a => a.Value.Length))
                working = AliasRegex(alias.Value, alias.IsTicker).Replace(working, " ");

        working = ReportBoilerplate().Replace(working, " ");
        // A profit-versus-loss paraphrase commonly asks about net income. Add the
        // accounting vocabulary for retrieval, while generation keeps the original
        // question. Do not rewrite explicit gross/operating/segment profit metrics.
        if (Regex.IsMatch(working, @"\bprofit\b", RegexOptions.IgnoreCase)
            && Regex.IsMatch(working, @"\bloss\b", RegexOptions.IgnoreCase)
            && !Regex.IsMatch(working, @"\b(?:net income|gross|operating|segment|EBITDA)\b", RegexOptions.IgnoreCase))
            working += " net income";
        var keywords = Word().Matches(working).Select(m => m.Value).Where(w => !Filler.Contains(w))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(32).ToArray();
        if (months.Length > 1)
        {
            // Filing comparisons need content vocabulary, rather than repeated report/date wording.
            working = ComparisonBoilerplate().Replace(working, " ");
            working = Sale().Replace(working, "sale divestment closing");
            if (Why().IsMatch(question) && Number().IsMatch(working))
            {
                // Search for the reporting-basis explanation as well as the figures themselves.
                working = FiscalYear().Replace(working, " ");
                working = Number().Replace(working, " ");
                working += " difference comparative financial information recast";
            }
        }
        var words = Word().Matches(working).Select(m => m.Value).Where(w => !Filler.Contains(w)).ToArray();
        var searchText = words.Length > 0 ? string.Join(' ', words) : question.Trim();
        return new(searchText, keywords, ticker, year, date,
            !string.IsNullOrWhiteSpace(explicitTicker) ? "explicit" : ticker is null ? null : "question",
            request.FiscalYear is not null ? "explicit" : inferredYear is null ? null : "question", warnings,
            FilingMonths: months);
    }

    private static IEnumerable<(string Value, bool IsTicker)> Aliases(SearchCompany company) =>
        company.Names.Append(company.Name).SelectMany(n => new[] { n, CompanyNames.Normalize(n) })
            .Where(n => n.Length > 1).Distinct(StringComparer.OrdinalIgnoreCase).Select(n => (n, false))
            .Concat(company.Tickers.Append(company.Ticker).Distinct(StringComparer.OrdinalIgnoreCase).Select(t => (t, true)));

    private static Regex AliasRegex(string alias, bool ticker) => new(
        @"(?<![\p{L}\p{N}])" + Regex.Escape(alias) + @"(?:['’]s)?(?![\p{L}\p{N}])",
        // Short ticker symbols such as BE must not match ordinary lower-case words in a question.
        ticker && alias.Length < 3 ? RegexOptions.None : RegexOptions.IgnoreCase,
        TimeSpan.FromMilliseconds(100));

    [GeneratedRegex(@"\b(?:[A-Za-z]+ \d{1,2}, \d{4}|\d{4}-\d{2}-\d{2})\b", RegexOptions.IgnoreCase)]
    private static partial Regex CalendarDate();

    [GeneratedRegex(@"\bfiled\s+on\s+([A-Za-z]+ \d{1,2}, \d{4}|\d{4}-\d{2}-\d{2})\b", RegexOptions.IgnoreCase)]
    private static partial Regex FiledOn();

    [GeneratedRegex(@"\bfiled\s+in\s+([A-Za-z]+\s+\d{4})\b", RegexOptions.IgnoreCase)]
    private static partial Regex FiledIn();

    [GeneratedRegex(@"\b(?:FY\s*|fiscal\s+year\s+)(19\d{2}|20\d{2}|21\d{2}|2200)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FiscalYear();

    [GeneratedRegex(@"\b(?:19\d{2}|20\d{2}|21\d{2}|2200)\b")]
    private static partial Regex Year();

    [GeneratedRegex(@"\b(?:according\s+to\s+)?(?:the\s+)?(?:annual|quarterly)\s+(?:report|filing)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ReportBoilerplate();

    [GeneratedRegex(@"\b(?:compare|status|each|reporting\s+point|same\s+fiscal\s+year|million|billion|while|it)\b|['’]s\b", RegexOptions.IgnoreCase)]
    private static partial Regex ComparisonBoilerplate();

    [GeneratedRegex(@"\bsale\b", RegexOptions.IgnoreCase)]
    private static partial Regex Sale();

    [GeneratedRegex(@"^\s*why\b", RegexOptions.IgnoreCase)]
    private static partial Regex Why();

    [GeneratedRegex(@"\b\d+(?:\.\d+)?\b")]
    private static partial Regex Number();

    [GeneratedRegex(@"[\p{L}\p{N}]+(?:[.\-][\p{L}\p{N}]+)*")]
    private static partial Regex Word();
}

public sealed record SearchCompany(Guid Id, string Ticker, string Name, IReadOnlyList<string> Tickers, IReadOnlyList<string> Names);
public sealed record QueryAnalysis(string SearchText, IReadOnlyList<string> Keywords, string? Ticker,
    int? FiscalYear, DateOnly? FilingDate, string? TickerSource, string? FiscalYearSource, IReadOnlyList<string> Warnings,
    string Version = "query-analysis-v2", IReadOnlyList<DateOnly>? FilingMonths = null);
