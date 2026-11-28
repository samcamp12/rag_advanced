using FinancialRag.Application.Rag;
using FinancialRag.Domain.Abstractions;

namespace FinancialRag.Tests.Unit;

public class QueryRerankerTests
{
    private static RetrievalHit Financial(string text, string period, double score = 0.5) =>
        RagTests.Hit(text) with { ContextHeader = $"Example (EX) | {period}", Score = score };

    [Fact]
    public void Dollar_net_income_row_beats_repeated_margin_and_expense_terms()
    {
        var margin = Financial("Net income for the six months.\n| Revenue | 100 % |\n| Net income (loss) | 18 % |", "Q2 FY2025", 0.9);
        var wrongPeriod = Financial("| Net income (loss) | $ 900 | $ 1,000 |", "Q2 FY2026", 0.8);
        var dollars = Financial("| Net income (loss) | $ 12,345 | $ 23,456 |", "Q2 FY2025", 0.4);
        var ranked = QueryReranker.Rank([margin, wrongPeriod, dollars], "net income Q2 2025 and first six months 2025");
        Assert.Equal(dollars.ChunkId, ranked[0].ChunkId);
    }

    [Fact]
    public void First_trading_evidence_beats_an_IPO_completion_date()
    {
        var completion = RagTests.Hit("Shares offered to the public at $17; the IPO completed on April 25.");
        var trading = RagTests.Hit("Class A shares began trading on the NYSE on April 21 at an offering price of $17.");
        Assert.Equal(trading.ChunkId, QueryReranker.Rank([completion, trading],
            "At what price were shares offered to the public and when could investors first trade on the NYSE?")[0].ChunkId);
    }

    [Fact]
    public void Annual_and_nine_month_calculation_keeps_both_operands_before_near_duplicates()
    {
        var quarterly = Enumerable.Range(0, 6).Select(_ => Financial(
            "Nine months ended September 30, 2024\n| Revenue | $ 123,456 |", "10-Q | Q3 FY2024", 0.9)).ToArray();
        var annual = Financial("Year ended December 31, 2024\n| Total revenue | $ 200,000 |", "10-K | FY2024", 0.4);
        var ranked = QueryReranker.Rank([.. quarterly, annual], "Using full-year and nine-month results, what was Q4 2024 revenue?");
        Assert.Contains(ranked.Take(2), h => h.ChunkId == annual.ChunkId);
        Assert.Contains(ranked.Take(2), h => h.Text.Contains("Nine months"));
    }

    [Fact]
    public void Multi_quarter_question_reserves_evidence_for_each_explicit_quarter()
    {
        var q3 = Enumerable.Range(0, 8).Select(_ => Financial("| Revenue | $ 30,000 |", "Q3 FY2026", 0.9)).ToArray();
        var q1 = Financial("| Revenue | $ 10,000 |", "Q1 FY2026", 0.5);
        var q2 = Financial("| Revenue | $ 20,000 |", "Q2 FY2026", 0.6);
        var ranked = QueryReranker.Rank([.. q3, q2, q1], "Do Q1, Q2, and Q3 2026 revenues reconcile to nine-month revenue?");
        Assert.Equal([q1.ChunkId, q2.ChunkId, q3[0].ChunkId], ranked.Take(3).Select(h => h.ChunkId));
    }

    [Fact]
    public void A_filing_period_label_does_not_turn_a_percentage_into_a_dollar_amount()
    {
        var margin = Financial("| Revenue | 100 % |\n| Net income | 20 % |", "Q2 FY2025", 0.9);
        var dollars = Financial("| Net income | $ 42,000 |", "Q2 FY2026", 0.5);
        Assert.Equal(dollars.ChunkId, QueryReranker.Rank([margin, dollars], "net income Q2 2025")[0].ChunkId);
    }

    [Theory]
    [InlineData("advertising", "Advertising")]
    [InlineData("other", "Other")]
    public void A_specific_revenue_category_is_not_replaced_by_total_revenue(string queryCategory, string rowCategory)
    {
        var total = Financial("| Total revenue | $ 100,000 |", "Q2 FY2025", 0.9);
        var category = Financial($"| {rowCategory} revenue | $ 10,000 |", "Q2 FY2025", 0.4);
        Assert.Equal(category.ChunkId, QueryReranker.Rank([total, category], $"{queryCategory} revenue Q2 2025")[0].ChunkId);
    }
}
