using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FinancialRag.Application.Health;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FinancialRag.Tests.Unit;

public class HealthEndpointTests
{
    private sealed class FakeDiagnostics(DatabaseStatus status) : IDatabaseDiagnostics
    {
        public Task<DatabaseStatus> CheckAsync(CancellationToken cancellationToken) => Task.FromResult(status);
    }

    private static WebApplicationFactory<Program> CreateFactory(DatabaseStatus status) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            // No real database or API key is needed: the connection string is never opened.
            b.UseSetting("ConnectionStrings:Postgres", "Host=localhost;Database=unused");
            b.ConfigureServices(s => s.Replace(ServiceDescriptor.Scoped<IDatabaseDiagnostics>(_ => new FakeDiagnostics(status))));
        });

    [Fact]
    public async Task Health_returns_ok_without_database()
    {
        using var factory = CreateFactory(new DatabaseStatus(false, false, null, [], "down"));
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Ready_returns_200_when_database_and_pgvector_ready()
    {
        using var factory = CreateFactory(new DatabaseStatus(true, true, "0.8.0", [], null));
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/health/ready");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("ready").GetBoolean());
    }

    [Fact]
    public async Task Ready_returns_503_when_pgvector_missing()
    {
        using var factory = CreateFactory(new DatabaseStatus(true, false, null, [], null));
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/health/ready");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public void Missing_connection_string_fails_startup_with_clear_message()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            b.UseSetting("ConnectionStrings:Postgres", ""));

        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("ConnectionStrings", ex.ToString());
    }
}
