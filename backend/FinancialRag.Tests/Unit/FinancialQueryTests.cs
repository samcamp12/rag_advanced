using FinancialRag.Application.Rag;
using FinancialRag.Infrastructure.Ingestion;

namespace FinancialRag.Tests.Unit;

public class FinancialQueryTests
{
    private static readonly SearchCompany Nebius = new(Guid.NewGuid(), "NBIS", "Nebius Group N.V.", ["YNDX"], ["Yandex N.V."]);
    private static readonly SearchCompany Bloom = new(Guid.NewGuid(), "BE", "Bloom Energy Corporation", [], []);
    [Theory]
    [InlineData("According to the annual report filed on April 20, 2022, what were revenues for fiscal year 2021?", "2022-04-20")]
    [InlineData("Report FILED ON 2023-04-20: consolidated revenues?", "2023-04-20")]
    [InlineData("What were revenues for fiscal year 2021?", null)]
    [InlineData("What was revenue on April 20, 2022?", null)]
    [InlineData("Compare reports filed on April 20, 2022 and April 20, 2023.", null)]
    [InlineData("Report filed on February 30, 2022", null)]
    public void Filing_date_is_explicit_unambiguous_and_distinct_from_fiscal_year(string question, string? expected)
    {
        Assert.Equal(expected, FinancialQuery.FilingDate(question)?.ToString("yyyy-MM-dd"));
    }

    [Fact]
    public void Question_extracts_alias_fiscal_year_filing_date_and_metric_without_a_revenue_rule()
    {
        var question = "According to the annual report filed on April 20, 2022, what were Yandex’s total consolidated revenues for fiscal year 2021?";
        var result = FinancialQuery.Analyze(new AskRequest(question), [Nebius]);
        Assert.Equal("NBIS", result.Ticker);
        Assert.Equal(2021, result.FiscalYear);
        Assert.Equal(new DateOnly(2022, 4, 20), result.FilingDate);
        Assert.Equal("total consolidated revenues", result.SearchText);
        Assert.Equal(["total", "consolidated", "revenues"], result.Keywords);
        Assert.Equal("question", result.TickerSource);
        Assert.Equal("question", result.FiscalYearSource);
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData("What were YNDX's net losses for FY2021?", "net losses", 2021)]
    [InlineData("What costs are not included in Yandex's operating expenses for FY2021?", "costs not included operating expenses", 2021)]
    [InlineData("What were Yandex Market segment revenues for fiscal year 2021?", "Market segment revenues", 2021)]
    [InlineData("What was Yandex's cash balance?", "cash balance", null)]
    public void Cleanup_preserves_metric_qualifiers_negation_and_missing_periods(string question, string searchText, int? year)
    {
        var result = FinancialQuery.Analyze(new AskRequest(question), [Nebius]);
        Assert.Equal("NBIS", result.Ticker);
        Assert.Equal(year, result.FiscalYear);
        Assert.Equal(searchText, result.SearchText);
    }

    [Theory]
    [InlineData("Compare Yandex's revenues for FY2021 and FY2022.")]
    [InlineData("Compare Yandex's revenues for fiscal year 2021 and 2022.")]
    [InlineData("Compare Yandex's revenues between 2021 and 2022.")]
    [InlineData("Compare Yandex's revenues for FY2021 with the year ended December 31, 2022.")]
    public void Cross_period_questions_do_not_silently_select_one_year(string question)
    {
        var result = FinancialQuery.Analyze(new AskRequest(question), [Nebius]);
        Assert.Null(result.FiscalYear);
        Assert.Contains("2021", result.SearchText);
        Assert.Contains("2022", result.SearchText);
    }

    [Fact]
    public void Multiple_companies_are_not_narrowed_to_the_first_one()
    {
        var result = FinancialQuery.Analyze(new AskRequest("Compare Yandex and Bloom Energy cash balances."), [Nebius, Bloom]);
        Assert.Null(result.Ticker);
        Assert.Contains("Yandex", result.SearchText);
        Assert.Contains("Bloom", result.SearchText);
    }

    [Fact]
    public void Explicit_UI_filters_take_precedence_and_old_ticker_aliases_resolve()
    {
        var result = FinancialQuery.Analyze(new AskRequest("Yandex revenue for FY2021?", Ticker: "YNDX", FiscalYear: 2022), [Nebius]);
        Assert.Equal("NBIS", result.Ticker);
        Assert.Equal(2022, result.FiscalYear);
        Assert.Equal("explicit", result.TickerSource);
        Assert.Equal("explicit", result.FiscalYearSource);
        Assert.Contains(result.Warnings, w => w.Contains("explicit fiscal-year"));
        var conflict = FinancialQuery.Analyze(new AskRequest("Yandex revenue?", Ticker: "BE"), [Nebius, Bloom]);
        Assert.Equal("BE", conflict.Ticker);
        Assert.Contains(conflict.Warnings, w => w.Contains("explicit company"));
    }

    [Fact]
    public void Short_ticker_does_not_match_an_ordinary_word_and_unknown_companies_are_not_invented()
    {
        Assert.Null(FinancialQuery.Analyze(new AskRequest("Will revenue be higher?"), [Bloom]).Ticker);
        Assert.Null(FinancialQuery.Analyze(new AskRequest("Acme revenue in 2021?"), [Nebius]).Ticker);
        Assert.Null(FinancialQuery.Analyze(new AskRequest("Acme revenue in 2021?"), [Nebius]).FiscalYear);
    }

    [Fact]
    public void Alias_and_query_are_data_not_a_fixed_company_or_metric_list()
    {
        var company = new SearchCompany(Guid.NewGuid(), "MOON", "Moonbeam Ltd", ["OLDMOON"], ["Lunar Analytics Inc."]);
        var result = FinancialQuery.Analyze(new AskRequest("What were Lunar Analytics' research costs for FY2023?"), [company]);
        Assert.Equal("MOON", result.Ticker);
        Assert.Equal(2023, result.FiscalYear);
        Assert.Equal("research costs", result.SearchText);
    }

    [Fact]
    public async Task Explicit_filing_date_is_passed_to_retrieval_and_saved_in_trace()
    {
        var retriever = new RagTests.FakeRetriever([]);
        var store = new RagTests.FakeStore();
        await RagTests.Service(retriever, new RagTests.FakeModel("{}"), store).AskAsync(Guid.NewGuid(),
            new AskRequest("Report filed on April 20, 2022: consolidated revenues for 2021?", FiscalYear: 2021), default);
        Assert.Equal(new DateOnly(2022, 4, 20), retriever.Last!.FilingDate);
        Assert.Equal(2021, retriever.Last.FiscalYear);
        Assert.Equal(new DateOnly(2022, 4, 20), Assert.Single(store.Runs).Retrieval!.FilingDate);
        Assert.DoesNotContain("2022", retriever.Last.Query); // The explicit filing date is represented by its filter.
        Assert.Contains("2021", retriever.Last.Query); // An unqualified year stays in search text.
        Assert.Equal("vector", store.Runs[0].Retrieval!.RetrievalStrategy);
    }

    [Fact]
    public async Task Original_question_is_sent_to_generation_but_embedding_usage_counts_the_focused_query()
    {
        var hit = RagTests.Hit();
        var store = new RagTests.FakeStore { SearchCompanies = [Nebius] };
        var retriever = new RagTests.FakeRetriever([hit]);
        var model = new RagTests.FakeModel(RagTests.Draft(hit));
        var question = "According to the annual report filed on April 20, 2022, what were Yandex's total consolidated revenues for fiscal year 2021?";
        var answer = await RagTests.Service(retriever, model, store).AskAsync(Guid.NewGuid(), new AskRequest(question), default);
        Assert.Equal("total consolidated revenues", retriever.Last!.Query);
        Assert.Contains("According to the annual report", model.Last!.UserPrompt);
        Assert.Equal(new TiktokenTextTokenizer().CountTokens(retriever.Last.Query), answer.Usage.QueryEmbeddingTokensEstimated);
        Assert.Equal(retriever.Last.Query, store.Runs[0].Retrieval!.QueryAnalysis!.SearchText);
    }
}
