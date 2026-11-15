using FinancialRag.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;
using Pgvector;

namespace FinancialRag.Tests.Unit;

public class LiveFactAttribute : FactAttribute
{
    public LiveFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RUN_LIVE_TESTS")))
        {
            Skip = "Live test: set RUN_LIVE_TESTS=1 and ConnectionStrings__Postgres to a migrated database.";
        }
    }
}

public class DatabaseModelTests
{
    [Fact]
    public void Model_declares_pgvector_extension_and_seeds_target_companies()
    {
        using var db = new AppDbContextFactory().CreateDbContext([]);

        var designModel = ((IInfrastructure<IServiceProvider>)db).Instance.GetRequiredService<IDesignTimeModel>().Model;
        Assert.Contains(designModel.GetPostgresExtensions(), e => e.Name == "vector");
        var tickers = designModel.FindEntityType(typeof(FinancialRag.Domain.Entities.Company))!
            .GetSeedData().Select(s => (string)s["Ticker"]!).Order().ToArray();
        Assert.Equal(["BE", "CRCL", "IREN", "NBIS"], tickers);
    }

    [LiveFact]
    public async Task Live_database_is_migrated_and_supports_vector_round_trip()
    {
        using var db = new AppDbContextFactory().CreateDbContext([]);

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(4, await db.Companies.CountAsync());

        var distance = await db.Database
            .SqlQuery<double>($"SELECT ('[1,2,3]'::vector <-> {new Vector(new float[] { 1, 2, 4 })})::float8 AS \"Value\"")
            .SingleAsync();
        Assert.Equal(1.0, distance, 5);
    }
}
