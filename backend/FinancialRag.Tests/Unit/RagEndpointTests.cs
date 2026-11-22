using System.Net;
using System.Net.Http.Json;
using FinancialRag.Application.Rag;
using FinancialRag.Domain.Abstractions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FinancialRag.Tests.Unit;

public class RagEndpointTests
{
    private static WebApplicationFactory<Program> Factory(RagTests.FakeStore store, string environment = "Development") =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment(environment);
            b.UseSetting("ConnectionStrings:Postgres", "Host=localhost;Database=unused");
            b.ConfigureServices(s =>
            {
                s.Replace(ServiceDescriptor.Scoped<IRagStore>(_ => store));
                s.Replace(ServiceDescriptor.Scoped<IRetriever>(_ => new RagTests.FakeRetriever([])));
                s.Replace(ServiceDescriptor.Scoped<IChatModel>(_ => new RagTests.FakeModel("{}")));
            });
        });

    [Fact]
    public async Task Ask_returns_trace_and_abstains_without_evidence_and_trace_can_be_loaded()
    {
        var store = new RagTests.FakeStore();
        using var factory = Factory(store); using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/chat/ask", new AskRequest("What is the budget?"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var answer = (await response.Content.ReadFromJsonAsync<AskResponse>())!;
        Assert.True(answer.Abstained);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/rag-runs/{answer.RetrievalTraceId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/rag-runs/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/retrieval/chunks/{Guid.NewGuid()}")).StatusCode);
    }

    [Theory]
    [InlineData("", "rag")]
    [InlineData("Budget?", "agent")]
    public async Task Invalid_questions_and_unimplemented_modes_return_400(string question, string mode)
    {
        using var factory = Factory(new RagTests.FakeStore()); using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/chat/ask", new AskRequest(question, Mode: mode))).StatusCode);
    }

    [Fact]
    public async Task Debug_is_development_only_and_unknown_document_scope_returns_404()
    {
        using var factory = Factory(new RagTests.FakeStore(), "Production"); using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/retrieval/debug", new AskRequest("Budget?"))).StatusCode);
        using var devFactory = Factory(new RagTests.FakeStore { DocumentsExist = false }); using var dev = devFactory.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await dev.PostAsJsonAsync("/api/chat/ask", new AskRequest("Budget?", DocumentIds: [Guid.NewGuid()]))).StatusCode);
    }
}
