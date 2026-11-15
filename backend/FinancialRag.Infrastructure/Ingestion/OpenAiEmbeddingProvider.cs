using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FinancialRag.Application.Configuration;
using FinancialRag.Domain.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FinancialRag.Infrastructure.Ingestion;

/// <summary>Calls the OpenAI embeddings REST endpoint with retry/backoff on 429 and 5xx. Server-side only.</summary>
public sealed class OpenAiEmbeddingProvider(
    HttpClient http,
    IOptions<OpenAiOptions> options,
    ILogger<OpenAiEmbeddingProvider> logger) : IEmbeddingProvider
{
    public const int MaxRetries = 5;

    private readonly OpenAiOptions _options = options.Value;

    public string Model => _options.EmbeddingModel;

    public int Dimensions => _options.EmbeddingDimensions;

    /// <summary>Test hook so retry tests do not sleep.</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> inputs, CancellationToken cancellationToken)
    {
        if (inputs.Count == 0) return [];
        if (!_options.IsConfigured)
            throw new EmbeddingProviderException(
                "OpenAI API key is not configured. Set OpenAI__ApiKey (see .env.example) and retry the job.",
                isConfigurationError: true);

        var body = new EmbeddingRequest(Model, inputs, Model.StartsWith("text-embedding-3", StringComparison.Ordinal) ? Dimensions : null);

        for (var attempt = 0; ; attempt++)
        {
            HttpResponseMessage? response = null;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "v1/embeddings") { Content = JsonContent.Create(body) };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
                response = await http.SendAsync(request, cancellationToken);

                if (response.IsSuccessStatusCode) return await ReadVectorsAsync(response, inputs.Count, cancellationToken);

                var retryable = response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
                if (!retryable || attempt >= MaxRetries) throw await ToExceptionAsync(response, cancellationToken);

                var wait = BackoffFor(attempt, response.Headers.RetryAfter);
                logger.LogWarning("Embedding request returned {Status}; retrying in {Delay}.", (int)response.StatusCode, wait);
                await Delay(wait, cancellationToken);
            }
            catch (HttpRequestException ex) when (attempt < MaxRetries)
            {
                var wait = BackoffFor(attempt, null);
                logger.LogWarning(ex, "Embedding request failed to send; retrying in {Delay}.", wait);
                await Delay(wait, cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                throw new EmbeddingProviderException("Could not reach the OpenAI API.", inner: ex);
            }
            finally
            {
                response?.Dispose();
            }
        }
    }

    private static TimeSpan BackoffFor(int attempt, RetryConditionHeaderValue? retryAfter)
    {
        if (retryAfter?.Delta is { } delta && delta > TimeSpan.Zero) return delta < TimeSpan.FromMinutes(1) ? delta : TimeSpan.FromMinutes(1);
        return TimeSpan.FromSeconds(Math.Min(Math.Pow(2, attempt), 30));
    }

    private async Task<IReadOnlyList<float[]>> ReadVectorsAsync(
        HttpResponseMessage response, int expected, CancellationToken cancellationToken)
    {
        var payload = await response.Content.ReadFromJsonAsync<EmbeddingResponse>(cancellationToken)
            ?? throw new EmbeddingProviderException("OpenAI returned an empty embeddings response.");
        var ordered = payload.Data.OrderBy(d => d.Index).ToList();

        if (ordered.Count != expected)
            throw new EmbeddingProviderException($"OpenAI returned {ordered.Count} embeddings for {expected} inputs.");
        if (ordered.Any(d => d.Embedding.Length != Dimensions))
            throw new EmbeddingProviderException(
                $"Embedding dimension mismatch: expected {Dimensions}, got {ordered.First(d => d.Embedding.Length != Dimensions).Embedding.Length}. Check OpenAI:EmbeddingModel and OpenAI:EmbeddingDimensions.",
                isConfigurationError: true);

        return ordered.Select(d => d.Embedding).ToList();
    }

    private static async Task<EmbeddingProviderException> ToExceptionAsync(HttpResponseMessage response, CancellationToken ct)
    {
        string? detail = null;
        try
        {
            var error = await response.Content.ReadFromJsonAsync<ErrorResponse>(ct);
            detail = error?.Error?.Message;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
        }

        var auth = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
        // Auth errors can echo a (masked) key fragment, so their detail is never surfaced.
        var message = $"OpenAI embeddings request failed with HTTP {(int)response.StatusCode}"
            + (auth ? ": the API key was rejected." : string.IsNullOrWhiteSpace(detail) ? "." : $": {detail}");
        return new EmbeddingProviderException(message, isConfigurationError: auth);
    }

    private sealed record EmbeddingRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("input")] IReadOnlyList<string> Input,
        [property: JsonPropertyName("dimensions"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Dimensions);

    private sealed record EmbeddingResponse([property: JsonPropertyName("data")] List<EmbeddingItem> Data);

    private sealed record EmbeddingItem(
        [property: JsonPropertyName("index")] int Index,
        [property: JsonPropertyName("embedding")] float[] Embedding);

    private sealed record ErrorResponse([property: JsonPropertyName("error")] ErrorBody? Error);

    private sealed record ErrorBody([property: JsonPropertyName("message")] string? Message);
}
