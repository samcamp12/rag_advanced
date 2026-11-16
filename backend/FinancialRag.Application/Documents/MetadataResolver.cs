using System.Text.Json;
using System.Text.Json.Serialization;
using FinancialRag.Domain.Entities;

namespace FinancialRag.Application.Documents;

/// <summary>Where a metadata value came from; stored per field so wrong values can be traced.</summary>
public static class MetadataSource
{
    public const string Form = "form";
    public const string Filename = "filename";
    public const string CoverPage = "cover-page";
    public const string BodyText = "body-text";
    public const string NameMatch = "name-match";
    public const string CompanyRecord = "company-record";
    public const string AssumedCalendar = "assumed-calendar";
    public const string Confirmed = "user-confirmed";
}

public enum IssueSeverity
{
    Info,
    Warning,

    /// <summary>The document is stored but not indexed until a user confirms the metadata.</summary>
    Blocking,
}

public sealed record MetadataIssue(string Field, string Code, IssueSeverity Severity, string Message);

public sealed record KnownIdentifier(CompanyIdentifierKind Kind, string Value, DateOnly? ValidFrom, DateOnly? ValidTo);

public sealed record KnownCompany(
    Guid Id, string Name, string Ticker, FiscalYearEnd? FiscalYearEnd, IReadOnlyList<KnownIdentifier> Identifiers);

public sealed record AliasToRecord(CompanyIdentifierKind Kind, string Value);

public sealed record ResolvedMetadata(
    KnownCompany? Company,
    string? Ticker,
    string? CompanyName,
    FilingType FilingType,
    DateOnly? FilingDate,
    DateOnly? PeriodEnd,
    int? FiscalYear,
    int? FiscalQuarter,
    string? AccessionNumber,
    string? TickerAsFiled,
    string? CompanyNameAsFiled,
    FiscalYearEnd? FiscalYearEnd,
    string? FiscalYearEndSource,
    IReadOnlyDictionary<string, string> Sources,
    IReadOnlyList<MetadataIssue> Issues,
    IReadOnlyList<AliasToRecord> Aliases)
{
    public bool NeedsReview => Issues.Any(i => i.Severity == IssueSeverity.Blocking);

    /// <summary>A company has to be created for <see cref="Ticker"/> because none is known.</summary>
    public bool IsNewCompany => Company is null && Ticker is not null;
}

/// <summary>What is stored in <c>documents.metadata_review</c>.</summary>
public sealed record MetadataReviewData(IReadOnlyList<MetadataIssue> Issues, string? ProposedTicker, string? ProposedCompanyName);

public static class MetadataJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return default;
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options);
        }
        catch (JsonException)
        {
            return default;
        }
    }
}

/// <summary>
/// Combines what the user typed, the EDGAR-style file name and the filing's cover page into one set of metadata.
/// Pure: it never touches the database, so every conflict rule is unit-testable.
/// </summary>
public static class MetadataResolver
{
    private const int MaxFilingLagDays = 400;

    public static ResolvedMetadata Resolve(
        string filename, string markdown, ValidatedMetadata user, IReadOnlyList<KnownCompany> companies)
    {
        var fn = FilenameMetadataParser.Parse(filename);
        var cover = CoverPageParser.Parse(markdown);
        var issues = new List<MetadataIssue>();
        var sources = new Dictionary<string, string>();

        var filingType = ResolveFilingType(user, fn, cover, issues, sources);
        var filingDate = ResolveFilingDate(user, fn, issues, sources);
        var periodEnd = ResolvePeriodEnd(user, cover, filingType, issues, sources);
        CheckDateOrder(filingDate, periodEnd, issues);

        var company = ResolveCompany(user, fn, cover, filingDate, companies, issues, sources);

        var (fiscalYear, fiscalQuarter, fye, fyeSource) = ResolveFiscal(
            user, cover, company.Existing, filingType, periodEnd, sources, issues);

        return new ResolvedMetadata(
            company.Existing, company.Ticker, company.NewName, filingType, filingDate, periodEnd, fiscalYear, fiscalQuarter,
            fn?.AccessionNumber, cover.PrimaryTicker, cover.RegistrantName, fye, fyeSource, sources, issues, company.Aliases);
    }

    private static FilingType ResolveFilingType(
        ValidatedMetadata user, FilenameMetadata? fn, CoverPageMetadata cover, List<MetadataIssue> issues, Dictionary<string, string> sources)
    {
        FilingType? fromName = null;
        if (fn is not null)
        {
            if (UploadValidator.TryParseFilingType(fn.Form, out var parsed)) fromName = parsed;
            else issues.Add(new("filingType", "unsupported_form", IssueSeverity.Warning,
                $"The file name says form {fn.Form}, which is not a supported form type; it is stored as OTHER."));
        }

        FilingType? fromCover = null;
        if (cover.Form is not null && UploadValidator.TryParseFilingType(cover.Form, out var coverParsed)) fromCover = coverParsed;

        var votes = new List<(string Source, FilingType Type)>();
        if (user.FilingType is { } u) votes.Add((MetadataSource.Form, u));
        if (fromName is { } n) votes.Add((MetadataSource.Filename, n));
        if (fromCover is { } c) votes.Add((MetadataSource.CoverPage, c));

        if (votes.Count == 0)
        {
            issues.Add(new("filingType", "form_unknown", IssueSeverity.Warning, "The form type could not be determined; it is stored as OTHER."));
            return FilingType.Other;
        }

        if (votes.Select(v => v.Type).Distinct().Count() > 1)
        {
            var detail = string.Join(", ", votes.Select(v => $"{v.Source}: {UploadValidator.FilingTypeToString(v.Type)}"));
            issues.Add(new("filingType", "form_mismatch", IssueSeverity.Blocking, $"The form type differs between sources ({detail})."));
        }

        sources["filingType"] = votes[0].Source;
        return votes[0].Type;
    }

    private static DateOnly? ResolveFilingDate(
        ValidatedMetadata user, FilenameMetadata? fn, List<MetadataIssue> issues, Dictionary<string, string> sources)
    {
        if (user.FilingDate is { } typed)
        {
            if (fn is not null && fn.FilingDate != typed)
                issues.Add(new("filingDate", "filing_date_mismatch", IssueSeverity.Blocking,
                    $"You entered filing date {typed:yyyy-MM-dd} but the file name says {fn.FilingDate:yyyy-MM-dd}."));
            sources["filingDate"] = MetadataSource.Form;
            return typed;
        }

        if (fn is not null)
        {
            sources["filingDate"] = MetadataSource.Filename;
            return fn.FilingDate;
        }

        issues.Add(new("filingDate", "filing_date_missing", IssueSeverity.Warning,
            "No filing date: name the file like 20251112-10-Q-Company-<accession>.md or enter it. Date filters cannot use this document."));
        return null;
    }

    private static DateOnly? ResolvePeriodEnd(
        ValidatedMetadata user, CoverPageMetadata cover, FilingType type, List<MetadataIssue> issues, Dictionary<string, string> sources)
    {
        if (user.PeriodEnd is { } typed)
        {
            if (cover.PeriodEnd is { } printed && printed != typed)
                issues.Add(new("periodEnd", "period_mismatch", IssueSeverity.Blocking,
                    $"You entered period end {typed:yyyy-MM-dd} but the cover page says {printed:yyyy-MM-dd}."));
            sources["periodEnd"] = MetadataSource.Form;
            return typed;
        }

        if (cover.PeriodEnd is { } fromCover)
        {
            sources["periodEnd"] = MetadataSource.CoverPage;
            return fromCover;
        }

        if (cover.BodyPeriodEnd is { } fromBody)
        {
            sources["periodEnd"] = MetadataSource.BodyText;
            issues.Add(new("periodEnd", "period_from_text", IssueSeverity.Info,
                $"Period end {fromBody:yyyy-MM-dd} was taken from \"months ended\" text in the body; check it if the release covers another period."));
            return fromBody;
        }

        issues.Add(type == FilingType.SixK
            ? new MetadataIssue("periodEnd", "period_missing", IssueSeverity.Info, "No reporting period found; 6-K announcements are dated by filing date.")
            : new MetadataIssue("periodEnd", "period_missing", IssueSeverity.Warning,
                "The reporting period could not be read from the cover page. Enter the period end so period filters can use this document."));
        return null;
    }

    private static void CheckDateOrder(DateOnly? filingDate, DateOnly? periodEnd, List<MetadataIssue> issues)
    {
        if (filingDate is not { } filed || periodEnd is not { } period) return;

        if (filed < period)
            issues.Add(new("filingDate", "date_order", IssueSeverity.Blocking,
                $"The filing date {filed:yyyy-MM-dd} is before the period end {period:yyyy-MM-dd}."));
        else if (filed.DayNumber - period.DayNumber > MaxFilingLagDays)
            issues.Add(new("periodEnd", "filing_lag", IssueSeverity.Warning,
                $"The filing came {filed.DayNumber - period.DayNumber} days after the period end; check both dates."));
    }

    private sealed record CompanyResolution(KnownCompany? Existing, string? Ticker, string? NewName, List<AliasToRecord> Aliases);

    private static CompanyResolution ResolveCompany(
        ValidatedMetadata user, FilenameMetadata? fn, CoverPageMetadata cover, DateOnly? at,
        IReadOnlyList<KnownCompany> companies, List<MetadataIssue> issues, Dictionary<string, string> sources)
    {
        var userTicker = user.Ticker;
        var coverTicker = cover.PrimaryTicker;
        var fileName = fn?.CompanyName;
        var coverName = cover.RegistrantName;
        var aliases = new List<AliasToRecord>();

        KnownCompany? ByTicker(string ticker) => FindByTicker(companies, ticker, at);

        bool Matches(KnownCompany c, string? name) =>
            CompanyNames.AreSame(c.Name, name)
            || c.Identifiers.Any(i => i.Kind == CompanyIdentifierKind.Name && CompanyNames.AreSame(i.Value, name) && IsValidAt(i, at));

        KnownCompany? ByName(string? name) => string.IsNullOrWhiteSpace(name) ? null : companies.FirstOrDefault(c => Matches(c, name));

        var documentNamesKnown = fileName is not null || coverName is not null;
        bool DocumentNameMatches(KnownCompany c) => Matches(c, fileName) || Matches(c, coverName);
        var registrant = coverName is null ? "" : $" (registrant \"{coverName}\")";

        if (cover.Tickers.Select(t => t.Symbol).Distinct().Count() > 1 && coverTicker is null)
            issues.Add(new("ticker", "ticker_ambiguous", IssueSeverity.Warning,
                $"The cover lists several symbols ({string.Join(", ", cover.Tickers.Select(t => t.Symbol).Distinct())}) and none is clearly the common shares."));

        KnownCompany? company;
        string? ticker;
        if (userTicker is not null)
        {
            sources["ticker"] = MetadataSource.Form;
            company = ByTicker(userTicker);
            ticker = company?.Ticker ?? userTicker;
            if (company is not null && !SameTicker(company.Ticker, userTicker))
                issues.Add(new("ticker", "ticker_alias_input", IssueSeverity.Info,
                    $"{userTicker} is a former or alternate ticker of {company.Name}; its current ticker {company.Ticker} is used."));

            if (coverTicker is not null && !SameTicker(coverTicker, userTicker))
            {
                var coverCompany = ByTicker(coverTicker);
                if (company is not null && coverCompany?.Id == company.Id)
                    issues.Add(new("ticker", "ticker_alias", IssueSeverity.Info,
                        $"The cover shows {coverTicker}, a registered alias of {company.Ticker}."));
                else if (company is not null && coverCompany is null && DocumentNameMatches(company))
                {
                    issues.Add(new("ticker", "ticker_changed", IssueSeverity.Warning,
                        $"The cover shows {coverTicker} but the company name matches {company.Name} ({company.Ticker}); treating it as a ticker change and recording {coverTicker} as a former ticker."));
                    aliases.Add(new(CompanyIdentifierKind.Ticker, coverTicker));
                }
                else
                    issues.Add(new("ticker", "ticker_mismatch", IssueSeverity.Blocking,
                        $"You entered {userTicker} but the cover page lists {coverTicker}{registrant}. Confirm which ticker is correct."));
            }
            else if (company is not null && documentNamesKnown && !DocumentNameMatches(company))
            {
                var severity = coverTicker is null ? IssueSeverity.Blocking : IssueSeverity.Warning;
                issues.Add(new("ticker", coverTicker is null ? "company_mismatch" : "name_differs", severity,
                    $"{userTicker} belongs to {company.Name}, but this document is named \"{fileName ?? coverName}\"{(coverName is not null && coverName != fileName ? registrant : "")}."));
            }
        }
        else if (coverTicker is not null)
        {
            sources["ticker"] = MetadataSource.CoverPage;
            company = ByTicker(coverTicker);
            if (company is null)
            {
                var byName = ByName(fileName) ?? ByName(coverName);
                if (byName is not null)
                {
                    company = byName;
                    issues.Add(new("ticker", "ticker_changed", IssueSeverity.Warning,
                        $"The cover lists {coverTicker} but {byName.Name} is registered as {byName.Ticker}; treating it as a ticker change and recording {coverTicker} as a former ticker."));
                    aliases.Add(new(CompanyIdentifierKind.Ticker, coverTicker));
                }
            }
            else if (documentNamesKnown && !DocumentNameMatches(company))
            {
                issues.Add(new("ticker", "name_differs", IssueSeverity.Warning,
                    $"The cover ticker {coverTicker} belongs to {company.Name}, but the document is named \"{fileName ?? coverName}\"."));
            }

            ticker = company?.Ticker ?? coverTicker;
        }
        else
        {
            company = ByName(fileName) ?? ByName(coverName) ?? ByName(user.CompanyName);
            ticker = company?.Ticker;
            if (company is not null)
            {
                sources["ticker"] = MetadataSource.NameMatch;
                issues.Add(new("ticker", "ticker_from_name", IssueSeverity.Warning,
                    $"No ticker on the cover; matched {company.Name} by name and used {company.Ticker}."));
            }
            else
                issues.Add(new("ticker", "ticker_missing", IssueSeverity.Blocking,
                    "No ticker was entered and none was found on the cover page. Enter the ticker to continue."));
        }

        if (company is not null && coverName is not null && Matches(company, fileName) && !Matches(company, coverName))
            aliases.Add(new(CompanyIdentifierKind.Name, coverName));

        if (fileName is not null && coverName is not null && !CompanyNames.AreSame(fileName, coverName)
            && !(company is not null && Matches(company, fileName) && Matches(company, coverName)))
            issues.Add(new("companyName", "name_renamed", IssueSeverity.Warning,
                $"The file name says \"{fileName}\" but the filing says \"{coverName}\". EDGAR labels files with the current name, so the company may have been renamed."));

        string? newName = null;
        if (company is null && ticker is not null)
        {
            newName = user.CompanyName ?? fileName ?? coverName;
            if (newName is null)
                issues.Add(new("companyName", "company_name_missing", IssueSeverity.Blocking,
                    $"{ticker} is not a known company and no company name was found. Enter the company name."));
            else
                issues.Add(new("companyName", "new_company", IssueSeverity.Info, $"A new company \"{newName}\" ({ticker}) will be created."));
        }

        return new CompanyResolution(company, ticker, newName, aliases);
    }

    /// <summary>Finds the company whose current ticker, or a ticker alias valid on <paramref name="at"/>, is <paramref name="ticker"/>.</summary>
    public static KnownCompany? FindByTicker(IReadOnlyList<KnownCompany> companies, string ticker, DateOnly? at) =>
        companies.FirstOrDefault(c => SameTicker(c.Ticker, ticker))
        ?? companies.FirstOrDefault(c => c.Identifiers.Any(i =>
            i.Kind == CompanyIdentifierKind.Ticker && SameTicker(i.Value, ticker) && IsValidAt(i, at)));

    public static (int? Year, int? Quarter, FiscalYearEnd? Fye, string? FyeSource) ResolveFiscal(
        ValidatedMetadata user, CoverPageMetadata cover, KnownCompany? company, FilingType type, DateOnly? periodEnd,
        Dictionary<string, string> sources, List<MetadataIssue> issues)
    {
        int? year = null, quarter = null;
        FiscalYearEnd? fye = null;
        string? fyeSource = null;

        if (periodEnd is { } period)
        {
            if (FiscalCalendar.IsAnnual(type))
            {
                fye = FiscalCalendar.FromAnnualPeriodEnd(period);
                fyeSource = sources.GetValueOrDefault("periodEnd", MetadataSource.CoverPage);
            }
            else if (company?.FiscalYearEnd is { } known)
            {
                fye = known;
                fyeSource = MetadataSource.CompanyRecord;
            }
            else if (cover.FiscalYearEndHint is { } hint)
            {
                fye = hint;
                fyeSource = MetadataSource.BodyText;
            }
            else
            {
                fye = FiscalCalendar.CalendarYear;
                fyeSource = MetadataSource.AssumedCalendar;
                issues.Add(new("fiscalYear", "fiscal_calendar_assumed", IssueSeverity.Warning,
                    "The fiscal year end is unknown, so the fiscal year and quarter assume a calendar year; upload the company's annual report or enter the fiscal year."));
            }

            var resolved = FiscalCalendar.Resolve(period, type, fye.Value);
            year = resolved.FiscalYear;
            quarter = resolved.FiscalQuarter;
            sources["fiscalYear"] = fyeSource;
            if (quarter is not null) sources["fiscalQuarter"] = fyeSource;
        }

        if (user.FiscalYear is { } typed)
        {
            if (year is { } derived && derived != typed)
                issues.Add(new("fiscalYear", "fiscal_year_differs", IssueSeverity.Warning,
                    $"You entered fiscal year {typed} but the period end implies FY{derived}."));
            year = typed;
            sources["fiscalYear"] = MetadataSource.Form;
        }

        return (year, quarter, fye, fyeSource);
    }

    private static bool SameTicker(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool IsValidAt(KnownIdentifier id, DateOnly? at) =>
        at is not { } date || ((id.ValidFrom is null || date >= id.ValidFrom) && (id.ValidTo is null || date <= id.ValidTo));
}
