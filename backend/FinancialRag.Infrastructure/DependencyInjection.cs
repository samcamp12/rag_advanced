using FinancialRag.Application.Configuration;
using FinancialRag.Application.Documents;
using FinancialRag.Application.Health;
using FinancialRag.Application.Ingestion;
using FinancialRag.Domain.Abstractions;
using FinancialRag.Infrastructure.Documents;
using FinancialRag.Infrastructure.Ingestion;
using FinancialRag.Infrastructure.Persistence;
using FinancialRag.Application.Rag;
using FinancialRag.Infrastructure.Rag;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace FinancialRag.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IValidateOptions<DatabaseOptions>, DatabaseOptionsValidator>();
        services.AddSingleton<IValidateOptions<OpenAiOptions>, OpenAiOptionsValidator>();

        services.AddOptions<DatabaseOptions>()
            .Configure(o => o.ConnectionString = configuration.GetConnectionString("Postgres") ?? "")
            .ValidateOnStart();
        services.AddOptions<OpenAiOptions>()
            .Configure(o => configuration.GetSection(OpenAiOptions.SectionName).Bind(o))
            .ValidateOnStart();

        services.AddDbContext<AppDbContext>((sp, options) =>
            options
                .UseNpgsql(sp.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString, o => o.UseVector())
                .UseSnakeCaseNamingConvention());
        services.TryAddScoped<IDatabaseDiagnostics, DatabaseDiagnostics>();

        services.AddSingleton<IValidateOptions<IngestionOptions>, IngestionOptionsValidator>();
        services.AddOptions<IngestionOptions>()
            .Configure(o => configuration.GetSection(IngestionOptions.SectionName).Bind(o))
            .ValidateOnStart();
        services.AddOptions<StorageOptions>()
            .Configure(o => configuration.GetSection(StorageOptions.SectionName).Bind(o));

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IDocumentParser, MarkdownDocumentParser>();
        services.AddSingleton<ITextTokenizer, TiktokenTextTokenizer>();
        services.AddHttpClient<IEmbeddingProvider, OpenAiEmbeddingProvider>(client =>
        {
            client.BaseAddress = new Uri("https://api.openai.com/");
            client.Timeout = TimeSpan.FromSeconds(120);
        });
        services.AddScoped<IDocumentService, DocumentService>();
        services.AddScoped<IngestionProcessor>();
        services.AddSingleton<IValidateOptions<RagOptions>, RagOptionsValidator>();
        services.AddOptions<RagOptions>().Configure(o => configuration.GetSection(RagOptions.SectionName).Bind(o)).ValidateOnStart();
        services.AddHttpClient<IChatModel, OpenAiChatModel>(client =>
        {
            client.BaseAddress = new Uri("https://api.openai.com/");
            client.Timeout = TimeSpan.FromSeconds(120);
        });
        services.AddScoped<IRetriever, VectorRetriever>();
        services.AddScoped<IRagStore, RagStore>();
        services.AddScoped<RagService>();

        return services;
    }

    /// <summary>Adds the queue-polling background service; call only from the worker host.</summary>
    public static IServiceCollection AddIngestionWorker(this IServiceCollection services) =>
        services.AddHostedService<IngestionWorker>();
}
