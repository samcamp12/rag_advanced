using FinancialRag.Application.Documents;
using FinancialRag.Application.Ingestion;
using FinancialRag.Domain.Entities;

namespace FinancialRag.Tests.Unit;

public class FilenameMetadataParserTests
{
    [Theory]
    [InlineData("20251112-10-Q-Circle Internet Group, Inc.-0001876042-25-000047.md", "2025-11-12", "10-Q", "Circle Internet Group, Inc.", "0001876042-25-000047")]
    [InlineData("20240426-20-F-Nebius Group N.V.-0001558370-24-005891.md", "2024-04-26", "20-F", "Nebius Group N.V.", "0001558370-24-005891")]
    [InlineData("20261105-10-Q-IREN Ltd-0001878848-26-000066.md", "2026-11-05", "10-Q", "IREN Ltd", "0001878848-26-000066")]
    [InlineData("20240229-6-K-Acme-Beta Holdings-0001234567-24-000001.markdown", "2024-02-29", "6-K", "Acme-Beta Holdings", "0001234567-24-000001")]
    public void Edgar_export_names_are_split_into_their_parts(string filename, string date, string form, string name, string accession)
    {
        var parsed = FilenameMetadataParser.Parse(filename);

        Assert.NotNull(parsed);
        Assert.Equal(DateOnly.Parse(date), parsed.FilingDate);
        Assert.Equal(form, parsed.Form);
        Assert.Equal(name, parsed.CompanyName);
        Assert.Equal(accession, parsed.AccessionNumber);
    }

    [Theory]
    [InlineData("notes.md")]
    [InlineData("20251340-10-Q-Circle-0001876042-25-000047.md")]
    [InlineData("20251112-10-Q-Circle-000187.md")]
    [InlineData("")]
    public void Other_names_are_not_parsed(string filename) => Assert.Null(FilenameMetadataParser.Parse(filename));
}

public class CoverPageParserTests
{
    private const string IrenCover = """
        ### UNITED STATES

        ### FORM 10-Q

        x QUARTERLY REPORT PURSUANT TO SECTION 13 OR 15(d) OF THE SECURITIES EXCHANGE ACT OF 1934

        ### For the quarterly period ended September 30, 2026

        o TRANSITION REPORT PURSUANT TO SECTION 13 OR 15(d) OF THE SECURITIES EXCHANGE ACT OF 1934

        ### For the transition period from ___________________ to ___________________

        ### IREN Limited

        ### (Exact name of registrant as specified in its charter)

        | Title of each class | Trading Symbol(s) | Name of each exchange on which registered |
        | --- | --- | --- |
        | Ordinary shares, no par value | IREN | The Nasdaq Global Select Market |

        Consolidated Financial Statements for the year ended June 30, 2026, and related notes.
        Refer to the Annual Report for the year ended June 30, 2026.
        """;

    // Table-style cover with zero-width spaces, a stray space before the comma and a former ticker.
    private const string NebiusCover = """
        ### FORM 20-F

        | ☒ | ANNUAL REPORT PURSUANT TO SECTION 13 OR 15(d) OF THE SECURITIES EXCHANGE ACT OF 1934 |
        | For the fiscal year ended December 31 , 2023 |  |

        ### YANDEX N.V.

        (Exact name of Registrant as specified in its charter)

        | Title of each class | ​ — ​ | Trading Symbol(s) | Name of each exchange on which registered |
        | --- | --- | --- | --- |
        | Class A Ordinary Shares | ​ | YNDX | NASDAQ Global Select Market |
        """;

    [Fact]
    public void Heading_style_10Q_cover_is_read()
    {
        var cover = CoverPageParser.Parse(IrenCover);

        Assert.Equal("10-Q", cover.Form);
        Assert.Equal(new DateOnly(2026, 9, 30), cover.PeriodEnd);
        Assert.Equal("IREN Limited", cover.RegistrantName);
        Assert.Equal("IREN", cover.PrimaryTicker);
        Assert.Equal(new FiscalYearEnd(6, 30), cover.FiscalYearEndHint);
    }

    [Fact]
    public void Table_style_20F_cover_is_read_despite_odd_spacing()
    {
        var cover = CoverPageParser.Parse(NebiusCover);

        Assert.Equal("20-F", cover.Form);
        Assert.Equal(new DateOnly(2023, 12, 31), cover.PeriodEnd);
        Assert.Equal("YANDEX N.V.", cover.RegistrantName);
        Assert.Equal("YNDX", cover.PrimaryTicker);
    }

    [Fact]
    public void Common_shares_win_over_warrants_and_unclear_lists_have_no_primary()
    {
        var withWarrants = CoverPageParser.Parse("""
            | Title of each class | Trading Symbol(s) | Name of each exchange |
            | --- | --- | --- |
            | Class A common stock | ABCD | NYSE |
            | Warrants, each exercisable for one share | ABCDW | NYSE |
            """);
        var unclear = CoverPageParser.Parse("""
            | Title of each class | Trading Symbol(s) | Name of each exchange |
            | --- | --- | --- |
            | Series A shares | ABCD | NYSE |
            | Series B shares | ABCE | NYSE |
            """);

        Assert.Equal("ABCD", withWarrants.PrimaryTicker);
        Assert.Equal(2, withWarrants.Tickers.Count);
        Assert.Null(unclear.PrimaryTicker);
    }

    [Fact]
    public void Tickers_none_and_not_applicable_are_ignored()
    {
        var cover = CoverPageParser.Parse("""
            | Title of each class | Trading Symbol(s) | Name of each exchange |
            | --- | --- | --- |
            | None | N/A | None |
            """);

        Assert.Empty(cover.Tickers);
    }

    [Fact]
    public void Six_K_period_comes_from_the_body_only_when_the_cover_has_none()
    {
        var sixK = CoverPageParser.Parse("FORM 6-K\n\nFor the month of April 2024\n\nResults for the three months ended March 31, 2024 were strong.");
        var tenQ = CoverPageParser.Parse("FORM 10-Q\n\nResults for the three months ended March 31, 2024 were strong.");

        Assert.Null(sixK.PeriodEnd);
        Assert.Equal(new DateOnly(2024, 3, 31), sixK.BodyPeriodEnd);
        Assert.Null(tenQ.BodyPeriodEnd);
    }

    [Fact]
    public void Amendments_are_not_mistaken_for_the_original_form()
    {
        Assert.Null(CoverPageParser.Parse("FORM 10-K/A\n\nAmendment No. 1").Form);
    }
}

public class FiscalCalendarTests
{
    [Theory]
    [InlineData("2026-09-30", FilingType.TenQ, 6, 2027, 1)]
    [InlineData("2026-12-31", FilingType.TenQ, 6, 2027, 2)]
    [InlineData("2025-09-30", FilingType.TenQ, 12, 2025, 3)]
    [InlineData("2023-12-31", FilingType.TwentyF, 12, 2023, null)]
    [InlineData("2026-06-30", FilingType.TenK, 6, 2026, null)]
    [InlineData("2026-01-03", FilingType.TenK, 12, 2025, null)]
    public void Fiscal_year_is_named_after_the_year_it_ends(string periodEnd, FilingType type, int fyEndMonth, int year, int? quarter)
    {
        var period = FiscalCalendar.Resolve(DateOnly.Parse(periodEnd), type, new FiscalYearEnd(fyEndMonth, 28));

        Assert.Equal(year, period.FiscalYear);
        Assert.Equal(quarter, period.FiscalQuarter);
    }

    [Theory]
    [InlineData("IREN Ltd", "IREN Limited")]
    [InlineData("Nebius Group N.V.", "Nebius Group")]
    [InlineData("Circle Internet Group, Inc.", "circle internet group")]
    [InlineData("The Bloom Energy Corporation", "Bloom Energy")]
    public void Company_names_compare_without_punctuation_and_legal_suffixes(string a, string b) =>
        Assert.True(CompanyNames.AreSame(a, b));

    [Fact]
    public void Different_companies_are_not_the_same_name() => Assert.False(CompanyNames.AreSame("Circle Internet", "Circle Health"));
}

public class MetadataResolverTests
{
    private const string IrenFile = "20261105-10-Q-IREN Ltd-0001878848-26-000066.md";
    private const string NebiusFile = "20240426-20-F-Nebius Group N.V.-0001558370-24-005891.md";

    private const string IrenText = """
        ### FORM 10-Q

        ### For the quarterly period ended September 30, 2026

        ### IREN Limited

        ### (Exact name of registrant as specified in its charter)

        | Title of each class | Trading Symbol(s) | Name of each exchange |
        | --- | --- | --- |
        | Ordinary shares, no par value | IREN | The Nasdaq Global Select Market |

        Statements for the year ended June 30, 2026 are in the Annual Report.
        """;

    private const string NebiusText = """
        ### FORM 20-F

        | For the fiscal year ended December 31 , 2023 |  |

        ### YANDEX N.V.

        (Exact name of Registrant as specified in its charter)

        | Title of each class | Trading Symbol(s) | Name of each exchange |
        | --- | --- | --- |
        | Class A Ordinary Shares | YNDX | NASDAQ |
        """;

    private static KnownCompany Company(string name, string ticker, params KnownIdentifier[] identifiers) =>
        new(Guid.NewGuid(), name, ticker, null, identifiers);

    private static readonly KnownIdentifier[] NebiusAliases =
    [
        new(CompanyIdentifierKind.Ticker, "YNDX", null, null),
        new(CompanyIdentifierKind.Name, "Yandex N.V.", null, null),
    ];

    private static ValidatedMetadata User(string? ticker = null, FilingType? type = null, DateOnly? periodEnd = null) =>
        new(ticker, null, null, type, null, periodEnd, null);

    private static IReadOnlyList<KnownCompany> Known() =>
        [Company("Circle Internet Group", "CRCL"), Company("IREN Limited", "IREN"), Company("Nebius Group", "NBIS", NebiusAliases)];

    [Fact]
    public void Ticker_form_dates_and_fiscal_quarter_are_detected_without_any_user_input()
    {
        var r = MetadataResolver.Resolve(IrenFile, IrenText, User(), Known());

        Assert.False(r.NeedsReview);
        Assert.Equal("IREN", r.Ticker);
        Assert.Equal(FilingType.TenQ, r.FilingType);
        Assert.Equal(new DateOnly(2026, 11, 5), r.FilingDate);
        Assert.Equal(new DateOnly(2026, 9, 30), r.PeriodEnd);
        Assert.Equal((2027, 1), (r.FiscalYear, r.FiscalQuarter));
        Assert.Equal("0001878848-26-000066", r.AccessionNumber);
        Assert.Equal("body-text", r.Sources["fiscalYear"]);
        Assert.Equal("cover-page", r.Sources["ticker"]);
    }

    [Fact]
    public void Registered_former_ticker_on_the_cover_is_accepted_silently()
    {
        var r = MetadataResolver.Resolve(NebiusFile, NebiusText, User("NBIS"), Known());

        Assert.False(r.NeedsReview);
        Assert.Equal("NBIS", r.Ticker);
        Assert.Equal("YNDX", r.TickerAsFiled);
        Assert.Equal("YANDEX N.V.", r.CompanyNameAsFiled);
        Assert.Contains(r.Issues, i => i.Code == "ticker_alias" && i.Severity == IssueSeverity.Info);
        Assert.Equal((2023, (int?)null), (r.FiscalYear, r.FiscalQuarter));
        Assert.Equal(new FiscalYearEnd(12, 31), r.FiscalYearEnd);
    }

    [Fact]
    public void Unregistered_ticker_change_is_accepted_with_a_warning_when_the_company_name_matches()
    {
        var known = new[] { Company("Nebius Group", "NBIS") };

        var r = MetadataResolver.Resolve(NebiusFile, NebiusText, User("NBIS"), known);

        Assert.False(r.NeedsReview);
        Assert.Contains(r.Issues, i => i.Code == "ticker_changed" && i.Severity == IssueSeverity.Warning);
        Assert.Contains(r.Aliases, a => a.Kind == CompanyIdentifierKind.Ticker && a.Value == "YNDX");
        Assert.Contains(r.Aliases, a => a.Kind == CompanyIdentifierKind.Name && a.Value == "YANDEX N.V.");
    }

    [Fact]
    public void Ticker_that_contradicts_the_cover_blocks_until_confirmed()
    {
        var r = MetadataResolver.Resolve(IrenFile, IrenText, User("CRCL"), Known());

        Assert.True(r.NeedsReview);
        var issue = Assert.Single(r.Issues, i => i.Severity == IssueSeverity.Blocking);
        Assert.Equal("ticker_mismatch", issue.Code);
        Assert.Contains("CRCL", issue.Message);
        Assert.Contains("IREN", issue.Message);
        Assert.Empty(r.Aliases);
    }

    [Fact]
    public void Typed_ticker_for_a_different_company_blocks_even_when_the_cover_has_no_ticker()
    {
        const string noSymbols = "### FORM 10-Q\n\n### For the quarterly period ended September 30, 2026\n\n### IREN Limited\n\n### (Exact name of registrant as specified in its charter)";

        var r = MetadataResolver.Resolve(IrenFile, noSymbols, User("CRCL"), Known());

        Assert.Contains(r.Issues, i => i.Code == "company_mismatch" && i.Severity == IssueSeverity.Blocking);
    }

    [Fact]
    public void Missing_ticker_is_matched_by_name_or_blocks()
    {
        const string noSymbols = "### FORM 10-Q\n\n### For the quarterly period ended September 30, 2026";

        var byName = MetadataResolver.Resolve(IrenFile, noSymbols, User(), Known());
        var unknown = MetadataResolver.Resolve("20261105-10-Q-Mystery Corp-0001878848-26-000066.md", noSymbols, User(), Known());

        Assert.Equal("IREN", byName.Ticker);
        Assert.Equal("name-match", byName.Sources["ticker"]);
        Assert.False(byName.NeedsReview);
        Assert.Contains(unknown.Issues, i => i.Code == "ticker_missing" && i.Severity == IssueSeverity.Blocking);
    }

    [Fact]
    public void Unknown_company_with_a_cover_ticker_is_created_from_the_file_name()
    {
        const string text = "### FORM 10-Q\n\n| Title of each class | Trading Symbol(s) | Name of each exchange |\n| --- | --- | --- |\n| Common stock | ZZZ | NYSE |";

        var r = MetadataResolver.Resolve("20250801-10-Q-Zeta Zebra Inc.-0001111111-25-000001.md", text, User(), Known());

        Assert.False(r.NeedsReview);
        Assert.True(r.IsNewCompany);
        Assert.Equal("ZZZ", r.Ticker);
        Assert.Equal("Zeta Zebra Inc.", r.CompanyName);
    }

    [Fact]
    public void Conflicting_form_type_or_period_blocks()
    {
        var wrongForm = MetadataResolver.Resolve("20261105-10-K-IREN Ltd-0001878848-26-000066.md", IrenText, User(), Known());
        var wrongPeriod = MetadataResolver.Resolve(IrenFile, IrenText, User(periodEnd: new DateOnly(2026, 6, 30)), Known());
        var wrongTyped = MetadataResolver.Resolve(IrenFile, IrenText, User(type: FilingType.TenK), Known());

        Assert.Contains(wrongForm.Issues, i => i.Code == "form_mismatch" && i.Severity == IssueSeverity.Blocking);
        Assert.Contains(wrongPeriod.Issues, i => i.Code == "period_mismatch" && i.Severity == IssueSeverity.Blocking);
        Assert.Contains(wrongTyped.Issues, i => i.Code == "form_mismatch");
    }

    [Fact]
    public void Filing_before_the_period_end_blocks()
    {
        var r = MetadataResolver.Resolve("20260801-10-Q-IREN Ltd-0001878848-26-000066.md", IrenText, User(), Known());

        Assert.Contains(r.Issues, i => i.Code == "date_order" && i.Severity == IssueSeverity.Blocking);
    }

    [Fact]
    public void Quarter_assumes_a_calendar_year_with_a_warning_only_when_nothing_better_is_known()
    {
        const string text = "### FORM 10-Q\n\n### For the quarterly period ended September 30, 2025\n\n| Title | Trading Symbol(s) | Exchange |\n| --- | --- | --- |\n| Common | ABC | NYSE |";

        var r = MetadataResolver.Resolve("20251105-10-Q-Abc Corp-0001111111-25-000002.md", text, User(), []);

        Assert.Equal((2025, 3), (r.FiscalYear, r.FiscalQuarter));
        Assert.Contains(r.Issues, i => i.Code == "fiscal_calendar_assumed");
    }

    [Fact]
    public void Company_record_fiscal_year_end_beats_the_calendar_assumption()
    {
        var known = new[] { new KnownCompany(Guid.NewGuid(), "Abc Corp", "ABC", new FiscalYearEnd(6, 30), []) };
        const string text = "### FORM 10-Q\n\n### For the quarterly period ended September 30, 2025\n\n| Title | Trading Symbol(s) | Exchange |\n| --- | --- | --- |\n| Common | ABC | NYSE |";

        var r = MetadataResolver.Resolve("20251105-10-Q-Abc Corp-0001111111-25-000002.md", text, User(), known);

        Assert.Equal((2026, 1), (r.FiscalYear, r.FiscalQuarter));
        Assert.Equal("company-record", r.Sources["fiscalYear"]);
    }

    [Fact]
    public void Time_context_is_prepended_with_both_current_and_as_filed_identity()
    {
        var nebius = new ContextHeaderInfo(
            "Nebius Group", "NBIS", "YANDEX N.V.", "YNDX", FilingType.TwentyF,
            new DateOnly(2023, 12, 31), 2023, null, new DateOnly(2024, 4, 26));
        var iren = new ContextHeaderInfo(
            "IREN Limited", "IREN", "IREN Limited", "IREN", FilingType.TenQ,
            new DateOnly(2026, 9, 30), 2027, 1, new DateOnly(2026, 11, 5));

        Assert.Equal(
            "Nebius Group (NBIS; filed as YANDEX N.V., YNDX) | 20-F | Fiscal year ended 2023-12-31 (FY2023) | Filed 2024-04-26 | Section: Item 5",
            ContextHeader.Build(nebius, "Item 5"));
        Assert.Equal(
            "IREN Limited (IREN) | 10-Q | Quarter ended 2026-09-30 (Q1 FY2027) | Filed 2026-11-05",
            ContextHeader.Build(iren, null));
    }
}
