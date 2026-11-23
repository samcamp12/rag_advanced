using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FinancialRag.Application.Configuration;
using FinancialRag.Domain.Abstractions;
using Microsoft.Extensions.Options;

namespace FinancialRag.Infrastructure.Rag;

/// <summary>Responses API with strict JSON output, no tools and no provider-side conversation storage.</summary>
public sealed class OpenAiChatModel(HttpClient http, IOptions<OpenAiOptions> options) : IChatModel
{
    public string Model => string.IsNullOrWhiteSpace(options.Value.GenerationModel)
        ? OpenAiOptions.DefaultGenerationModel : options.Value.GenerationModel.Trim();
    public Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;
    private static readonly JsonElement Schema = JsonDocument.Parse("""
        {"type":"object","properties":{
          "answerable":{"type":"boolean"},
          "claims":{"type":"array","items":{"type":"object","properties":{
            "text":{"type":"string"},
            "citations":{"type":"array","items":{"type":"object","properties":{
              "evidenceId":{"type":"string"}
            },"required":["evidenceId"],"additionalProperties":false}}
          },"required":["text","citations"],"additionalProperties":false}}
        },"required":["answerable","claims"],"additionalProperties":false}
        """).RootElement.Clone();
    private static readonly JsonElement VerificationSchema = JsonDocument.Parse("""
        {"type":"object","properties":{"reason":{"type":"string"},"supported":{"type":"boolean"}},
         "required":["reason","supported"],"additionalProperties":false}
        """).RootElement.Clone();

    public async Task<ChatCompletion> CompleteAsync(ChatRequest request, CancellationToken ct)
    {
        if (!options.Value.IsConfigured)
            throw new ChatModelException("OpenAI API key is not configured. Set OpenAI__ApiKey in .env and restart the API.", true);
        var body = new { model = Model, store = false, tools = Array.Empty<object>(), max_output_tokens = request.MaxOutputTokens,
            input = new[] { new { role = "system", content = request.SystemPrompt }, new { role = "user", content = request.UserPrompt } },
            text = new { format = new { type = "json_schema", name = request.VerifyEvidence ? "evidence_support" : "grounded_answer",
                strict = true, schema = request.VerifyEvidence ? VerificationSchema : Schema } } };
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var message = new HttpRequestMessage(HttpMethod.Post, "v1/responses") { Content = JsonContent.Create(body) };
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Value.ApiKey);
                using var response = await http.SendAsync(message, ct);
                if (!response.IsSuccessStatusCode)
                {
                    if (attempt < 2 && (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500))
                    {
                        var delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(1 << attempt);
                        await Delay(TimeSpan.FromSeconds(Math.Clamp(delay.TotalSeconds, 0, 15)), ct);
                        continue;
                    }
                    // Never echo upstream error bodies, which may contain key fragments or supplied content.
                    var configuration = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.BadRequest;
                    throw new ChatModelException($"OpenAI generation failed (HTTP {(int)response.StatusCode}). "
                        + (configuration ? "Check OpenAI__ApiKey and OpenAI__GenerationModel access and structured-output support, then restart the API."
                            : "The provider is busy or rate-limited. Try again shortly."), configuration);
                }
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                var root = json.RootElement;
                if (root.GetProperty("status").GetString() != "completed")
                    throw new ChatModelException("OpenAI did not complete the answer. Try a shorter question or increase Rag__MaxOutputTokens.");
                var parts = root.GetProperty("output").EnumerateArray()
                    .Where(o => o.TryGetProperty("type", out var type) && type.GetString() == "message")
                    .SelectMany(o => o.GetProperty("content").EnumerateArray()).ToArray();
                var refusal = parts.Any(p => p.GetProperty("type").GetString() == "refusal");
                var text = refusal ? "{\"answerable\":false,\"claims\":[]}"
                    : string.Concat(parts.Where(p => p.GetProperty("type").GetString() == "output_text").Select(p => p.GetProperty("text").GetString()));
                if (string.IsNullOrWhiteSpace(text)) throw new ChatModelException("OpenAI returned no answer text.");
                var usage = root.GetProperty("usage");
                return new ChatCompletion(text, usage.GetProperty("input_tokens").GetInt32(), usage.GetProperty("output_tokens").GetInt32(),
                    root.GetProperty("id").GetString(), root.GetProperty("model").GetString());
            }
            catch (HttpRequestException) { throw new ChatModelException("Could not reach the OpenAI API. Check connectivity and retry."); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ChatModelException("The OpenAI generation request timed out. Please retry."); }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
            { throw new ChatModelException("OpenAI returned an invalid generation response. Please retry."); }
        }
    }
}
