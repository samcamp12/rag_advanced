using System.Data.Common;
using FinancialRag.Application.Rag;
using FinancialRag.Domain.Abstractions;
using FinancialRag.Infrastructure.Persistence;

namespace FinancialRag.Api.Endpoints;

public static class RagEndpoints
{
    private static Guid OrganizationId => AppDbContext.DevelopmentOrganizationId;
    public static IEndpointRouteBuilder MapRagEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/chat/ask", (AskRequest request, RagService service, CancellationToken ct) =>
            Execute(async () => Results.Ok(await service.AskAsync(OrganizationId, request, ct)))).WithTags("Chat");
        app.MapGet("/api/chat/conversations", (IRagStore store, CancellationToken ct) =>
            Execute(async () => Results.Ok(await store.ListConversationsAsync(OrganizationId, ct)))).WithTags("Chat");
        app.MapGet("/api/chat/conversations/{id:guid}", (Guid id, IRagStore store, CancellationToken ct) =>
            Execute(async () => await store.GetConversationAsync(OrganizationId, id, ct) is { } runs ? Results.Ok(runs) : Results.NotFound())).WithTags("Chat");
        app.MapGet("/api/rag-runs/{id:guid}", (Guid id, IRagStore store, CancellationToken ct) =>
            Execute(async () => await store.GetRunAsync(OrganizationId, id, ct) is { } run ? Results.Ok(run) : Results.NotFound())).WithTags("Retrieval");
        app.MapGet("/api/retrieval/chunks/{id:guid}", (Guid id, IRagStore store, CancellationToken ct) =>
            Execute(async () => await store.GetChunkAsync(OrganizationId, id, ct) is { } chunk ? Results.Ok(chunk) : Results.NotFound())).WithTags("Retrieval");
        // Detailed ad-hoc retrieval is for the local development host until M6 authentication.
        app.MapPost("/api/retrieval/debug", (AskRequest request, RagService service, IWebHostEnvironment environment, CancellationToken ct) =>
            environment.IsDevelopment() ? Execute(async () => Results.Ok(await service.DebugAsync(OrganizationId, request, ct)))
                : Task.FromResult<IResult>(Results.NotFound())).WithTags("Retrieval");
        return app;
    }

    private static async Task<IResult> Execute(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (RagRequestException ex) { return ex.NotFound ? Results.NotFound() : Results.ValidationProblem(new Dictionary<string, string[]> { ["request"] = [ex.Message] }); }
        catch (ChatModelException ex) { return Results.Problem(ex.Message, statusCode: ex.IsConfigurationError ? 503 : 502); }
        catch (EmbeddingProviderException ex) { return Results.Problem(ex.Message, statusCode: ex.IsConfigurationError ? 503 : 502); }
        catch (DbException) { return Results.Problem("The database is unavailable or the M2 migration is missing. Run scripts/migrate.ps1 and check Settings.", statusCode: 503); }
    }
}
