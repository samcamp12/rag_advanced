namespace FinancialRag.Application.Health;

public interface IDatabaseDiagnostics
{
    Task<DatabaseStatus> CheckAsync(CancellationToken cancellationToken);
}

public sealed record DatabaseStatus(
    bool Reachable,
    bool PgVectorAvailable,
    string? PgVectorInstalledVersion,
    IReadOnlyList<string> PendingMigrations,
    string? Error);
