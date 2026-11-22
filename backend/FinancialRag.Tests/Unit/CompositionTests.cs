using FinancialRag.Application.Documents;
using FinancialRag.Domain.Abstractions;
using FinancialRag.Infrastructure.Ingestion;
using FinancialRag.Application.Rag;
using FinancialRag.Infrastructure.Rag;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace FinancialRag.Tests.Unit;

public class CompositionTests
{
    [Fact]
    public void Real_ingestion_services_resolve_from_the_container_without_credentials_or_database_access()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            b.UseSetting("ConnectionStrings:Postgres", "Host=localhost;Database=unused"));
        using var scope = factory.Services.CreateScope();

        Assert.IsType<OpenAiEmbeddingProvider>(scope.ServiceProvider.GetRequiredService<IEmbeddingProvider>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IDocumentService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IngestionProcessor>());
        Assert.IsType<VectorRetriever>(scope.ServiceProvider.GetRequiredService<IRetriever>());
        Assert.IsType<OpenAiChatModel>(scope.ServiceProvider.GetRequiredService<IChatModel>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<RagService>());
        Assert.Equal("markdown-1", scope.ServiceProvider.GetRequiredService<IDocumentParser>().ParserVersion);
    }
}
