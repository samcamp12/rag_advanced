using System.Net;
using System.Text;
using System.Text.Json;
using FinancialRag.Application.Configuration;
using FinancialRag.Domain.Abstractions;
using FinancialRag.Infrastructure.Rag;
using Microsoft.Extensions.Options;

namespace FinancialRag.Tests.Unit;

public class OpenAiChatModelTests
{
    private sealed class Handler(Func<int, HttpResponseMessage> response) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? Body { get; private set; }
        public string? Authorization { get; private set; }
        public string? Path { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Body = await request.Content!.ReadAsStringAsync(ct);
            Authorization = request.Headers.Authorization?.ToString();
            Path = request.RequestUri!.AbsolutePath;
            return response(Calls++);
        }
    }
    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status)
    { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    private static string Completed(string status = "completed") => JsonSerializer.Serialize(new {
        id = "resp-1", model = OpenAiOptions.DefaultGenerationModel, status,
        output = new object[] { new { type = "reasoning", summary = Array.Empty<object>() },
            new { type = "message", content = new[] { new { type = "output_text", text = "{\"answerable\":false,\"claims\":[]}" } } } },
        usage = new { input_tokens = 123, output_tokens = 45 } });
    private static OpenAiChatModel Model(Handler handler, string? key = "sk-test-secret") => new(
        new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com/") },
        Options.Create(new OpenAiOptions { ApiKey = key, GenerationModel = "" }))
        { Delay = (_, _) => Task.CompletedTask };

    [Fact]
    public async Task Uses_responses_strict_schema_no_tools_no_storage_and_records_actual_usage()
    {
        var handler = new Handler(_ => Json(HttpStatusCode.OK, Completed()));
        var result = await Model(handler).CompleteAsync(new ChatRequest("grounding", "question", 1500), default);
        using var json = JsonDocument.Parse(handler.Body!);
        var root = json.RootElement;
        Assert.Equal(OpenAiOptions.DefaultGenerationModel, root.GetProperty("model").GetString());
        Assert.False(root.GetProperty("store").GetBoolean());
        Assert.Equal(0, root.GetProperty("tools").GetArrayLength());
        Assert.Equal(1500, root.GetProperty("max_output_tokens").GetInt32());
        Assert.True(root.GetProperty("text").GetProperty("format").GetProperty("strict").GetBoolean());
        var citation = root.GetProperty("text").GetProperty("format").GetProperty("schema")
            .GetProperty("properties").GetProperty("claims").GetProperty("items").GetProperty("properties")
            .GetProperty("citations").GetProperty("items");
        Assert.Equal("evidenceId", Assert.Single(citation.GetProperty("required").EnumerateArray()).GetString());
        Assert.False(citation.GetProperty("properties").TryGetProperty("quotedExcerpt", out _));
        Assert.Equal("/v1/responses", handler.Path);
        Assert.Equal("Bearer sk-test-secret", handler.Authorization);
        Assert.Equal(123, result.InputTokens);
        Assert.Equal(45, result.OutputTokens);
        Assert.Equal("resp-1", result.ResponseId);
    }

    [Fact]
    public async Task Missing_credentials_fail_without_http()
    {
        var handler = new Handler(_ => Json(HttpStatusCode.OK, Completed()));
        var ex = await Assert.ThrowsAsync<ChatModelException>(() => Model(handler, null).CompleteAsync(new ChatRequest("x", "y"), default));
        Assert.True(ex.IsConfigurationError);
        Assert.Contains("OpenAI__ApiKey", ex.Message);
        Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(400)]
    [InlineData(404)]
    public async Task Configuration_errors_do_not_echo_provider_body_or_retry(int status)
    {
        var handler = new Handler(_ => Json((HttpStatusCode)status, "{\"error\":{\"message\":\"key sk-secret-123\"}}"));
        var ex = await Assert.ThrowsAsync<ChatModelException>(() => Model(handler).CompleteAsync(new ChatRequest("x", "y"), default));
        Assert.True(ex.IsConfigurationError);
        Assert.DoesNotContain("sk-", ex.Message);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Rate_limits_retry_with_a_bound_and_incomplete_answers_are_not_accepted()
    {
        var handler = new Handler(n => n < 2 ? Json(HttpStatusCode.TooManyRequests, "{}") : Json(HttpStatusCode.OK, Completed()));
        await Model(handler).CompleteAsync(new ChatRequest("x", "y"), default);
        Assert.Equal(3, handler.Calls);
        handler = new Handler(_ => Json(HttpStatusCode.OK, Completed("incomplete")));
        await Assert.ThrowsAsync<ChatModelException>(() => Model(handler).CompleteAsync(new ChatRequest("x", "y"), default));
        handler = new Handler(_ => Json(HttpStatusCode.TooManyRequests, "{}"));
        await Assert.ThrowsAsync<ChatModelException>(() => Model(handler).CompleteAsync(new ChatRequest("x", "y"), default));
        Assert.Equal(3, handler.Calls);
    }
}
