using FinancialRag.Application.Health;
using Microsoft.EntityFrameworkCore;

namespace FinancialRag.Infrastructure.Persistence;

public sealed class DatabaseDiagnostics(AppDbContext db) : IDatabaseDiagnostics
{
    public async Task<DatabaseStatus> CheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var ct = timeout.Token;

            var available = await db.Database
                .SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM pg_available_extensions WHERE name = 'vector'")
                .SingleAsync(ct) > 0;
            var installedVersion = await db.Database
                .SqlQueryRaw<string>("SELECT extversion AS \"Value\" FROM pg_extension WHERE extname = 'vector'")
                .SingleOrDefaultAsync(ct);
            var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();

            return new DatabaseStatus(true, available, installedVersion, pending, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Only the exception type is surfaced; messages may echo connection details.
            return new DatabaseStatus(false, false, null, [], $"Database check failed ({ex.GetType().Name}).");
        }
    }
}
