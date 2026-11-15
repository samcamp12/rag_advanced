using System.Net;
using System.Text;
using System.Text.Json;
using FinancialRag.Application.Configuration;
using FinancialRag.Domain.Abstractions;
using FinancialRag.Infrastructure.Ingestion;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FinancialRag.Tests.Unit;

public class OpenAiEmbeddingProviderTests
{
    private sealed class ScriptedHandler(params Func<HttpRequestMessage, HttpResponseMessage>[] script) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public List<string> Bodies { get; } = [];
        public string? LastAuthorization { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(ct));
            LastAuthorization = request.Headers.Authorization?.ToString();
            return script[Math.Min(Calls++, script.Length - 1)](request);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string Embeddings(int count, int dims, bool reverse = false)
    {
        var items = Enumerable.Range(0, count)
            .Select(i => new { index = i, embedding = Enumerable.Repeat((float)i, dims).ToArray() });
        if (reverse) items = items.Reverse();
        return JsonSerializer.Serialize(new { data = items });
    }

    private static (OpenAiEmbeddingProvider Provider, List<TimeSpan> Delays) Create(
        ScriptedHandler handler, string? apiKey = "sk-test-secret", string model = "text-embedding-3-small")
    {
        var delays = new List<TimeSpan>();
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com/") };
        var options = Options.Create(new OpenAiOptions { ApiKey = apiKey, EmbeddingModel = model, EmbeddingDimensions = 4 });
        var provider = new OpenAiEmbeddingProvider(http, options, NullLogger<OpenAiEmbeddingProvider>.Instance)
        {
            Delay = (d, _) => { delays.Add(d); return Task.CompletedTask; },
        };
        return (provider, delays);
    }

    [Fact]
    public async Task Missing_api_key_is_a_clear_configuration_error_and_sends_nothing()
    {
        var handler = new ScriptedHandler(_ => Json(HttpStatusCode.OK, "{}"));
        var (provider, _) = Create(handler, apiKey: null);

        var ex = await Assert.ThrowsAsync<EmbeddingProviderException>(() => provider.EmbedAsync(["x"], default));

        Assert.True(ex.IsConfigurationError);
        Assert.Contains("OpenAI__ApiKey", ex.Message);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task Returns_vectors_in_input_order_even_if_response_is_shuffled()
    {
        var handler = new ScriptedHandler(_ => Json(HttpStatusCode.OK, Embeddings(3, 4, reverse: true)));
        var (provider, _) = Create(handler);

        var vectors = await provider.EmbedAsync(["a", "b", "c"], default);

        Assert.Equal([0f, 1f, 2f], vectors.Select(v => v[0]).ToArray());
        Assert.Equal("Bearer sk-test-secret", handler.LastAuthorization);
        Assert.Contains("\"dimensions\":4", handler.Bodies[0]);
    }

    [Fact]
    public async Task Retries_429_then_succeeds_with_backoff()
    {
        var handler = new ScriptedHandler(
            _ => Json(HttpStatusCode.TooManyRequests, "{\"error\":{\"message\":\"slow down\"}}"),
            _ => Json(HttpStatusCode.InternalServerError, "{}"),
            _ => Json(HttpStatusCode.OK, Embeddings(1, 4)));
        var (provider, delays) = Create(handler);

        var vectors = await provider.EmbedAsync(["a"], default);

        Assert.Single(vectors);
        Assert.Equal(3, handler.Calls);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)], delays);
    }

    [Fact]
    public async Task Gives_up_after_max_retries()
    {
        var handler = new ScriptedHandler(_ => Json(HttpStatusCode.TooManyRequests, "{\"error\":{\"message\":\"quota\"}}"));
        var (provider, _) = Create(handler);

        var ex = await Assert.ThrowsAsync<EmbeddingProviderException>(() => provider.EmbedAsync(["a"], default));

        Assert.Equal(OpenAiEmbeddingProvider.MaxRetries + 1, handler.Calls);
        Assert.Contains("429", ex.Message);
        Assert.False(ex.IsConfigurationError);
    }

    [Fact]
    public async Task Unauthorized_is_not_retried_and_never_echoes_provider_detail()
    {
        var handler = new ScriptedHandler(_ => Json(HttpStatusCode.Unauthorized,
            "{\"error\":{\"message\":\"Incorrect API key provided: sk-test-****cret\"}}"));
        var (provider, _) = Create(handler);

        var ex = await Assert.ThrowsAsync<EmbeddingProviderException>(() => provider.EmbedAsync(["a"], default));

        Assert.Equal(1, handler.Calls);
        Assert.True(ex.IsConfigurationError);
        Assert.DoesNotContain("sk-", ex.Message);
    }

    [Fact]
    public async Task Dimension_mismatch_is_a_configuration_error()
    {
        var handler = new ScriptedHandler(_ => Json(HttpStatusCode.OK, Embeddings(1, 7)));
        var (provider, _) = Create(handler);

        var ex = await Assert.ThrowsAsync<EmbeddingProviderException>(() => provider.EmbedAsync(["a"], default));

        Assert.True(ex.IsConfigurationError);
        Assert.Contains("expected 4, got 7", ex.Message);
    }

    [Fact]
    public async Task Dimensions_parameter_is_only_sent_for_text_embedding_3_models()
    {
        var handler = new ScriptedHandler(_ => Json(HttpStatusCode.OK, Embeddings(1, 4)));
        var (provider, _) = Create(handler, model: "text-embedding-ada-002");

        await provider.EmbedAsync(["a"], default);

        Assert.DoesNotContain("dimensions", handler.Bodies[0]);
    }
}
