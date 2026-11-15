using FinancialRag.Application.Health;

namespace FinancialRag.Tests.Unit;

public class ReadinessEvaluatorTests
{
    private static readonly DatabaseStatus Healthy = new(true, true, "0.8.0", [], null);

    [Fact]
    public void Ready_when_database_pgvector_and_migrations_ok_without_openai_key()
    {
        var report = ReadinessEvaluator.Evaluate(Healthy, openAiConfigured: false);

        Assert.True(report.Ready);
        Assert.False(report.Checks.Single(c => c.Name == "openai").Healthy);
    }

    [Fact]
    public void Not_ready_when_database_unreachable()
    {
        var report = ReadinessEvaluator.Evaluate(new DatabaseStatus(false, false, null, [], "boom"), true);

        Assert.False(report.Ready);
        Assert.DoesNotContain(report.Checks, c => c.Name == "pgvector");
    }

    [Fact]
    public void Not_ready_when_pgvector_missing_on_server()
    {
        var report = ReadinessEvaluator.Evaluate(new DatabaseStatus(true, false, null, [], null), true);

        Assert.False(report.Ready);
        Assert.Contains("not installed", report.Checks.Single(c => c.Name == "pgvector").Detail);
    }

    [Fact]
    public void Not_ready_when_migrations_pending()
    {
        var report = ReadinessEvaluator.Evaluate(new DatabaseStatus(true, true, null, ["20260101_Init"], null), true);

        Assert.False(report.Ready);
        Assert.Contains("20260101_Init", report.Checks.Single(c => c.Name == "migrations").Detail);
    }
}
