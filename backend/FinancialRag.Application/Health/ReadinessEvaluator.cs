namespace FinancialRag.Application.Health;

public sealed record HealthCheckResult(string Name, bool Healthy, string Detail);

public sealed record ReadinessReport(bool Ready, IReadOnlyList<HealthCheckResult> Checks);

public static class ReadinessEvaluator
{
    /// <summary>
    /// Ready means the database is reachable, pgvector is installed in it and all migrations are applied.
    /// The OpenAI key is reported but never required, so health and tests work without credentials.
    /// </summary>
    public static ReadinessReport Evaluate(DatabaseStatus database, bool openAiConfigured)
    {
        var checks = new List<HealthCheckResult>
        {
            new("database", database.Reachable, database.Reachable ? "Connected." : database.Error ?? "Unreachable."),
        };

        if (database.Reachable)
        {
            var pgvectorDetail = database.PgVectorInstalledVersion is not null
                ? $"Extension 'vector' {database.PgVectorInstalledVersion} installed."
                : database.PgVectorAvailable
                    ? "pgvector is available on the server but the extension is not created. Apply migrations."
                    : "pgvector is not installed on the PostgreSQL server. See docs/RUNBOOK.md.";
            checks.Add(new("pgvector", database.PgVectorInstalledVersion is not null, pgvectorDetail));

            var migrationsHealthy = database.PendingMigrations.Count == 0;
            checks.Add(new(
                "migrations",
                migrationsHealthy,
                migrationsHealthy
                    ? "All migrations applied."
                    : $"{database.PendingMigrations.Count} pending: {string.Join(", ", database.PendingMigrations)}."));
        }

        // Informational only: does not affect readiness.
        checks.Add(new(
            "openai",
            openAiConfigured,
            openAiConfigured ? "API key configured." : "OpenAI API key not configured (required to index documents)."));

        var ready = checks.Where(c => c.Name != "openai").All(c => c.Healthy);
        return new ReadinessReport(ready, checks);
    }
}
