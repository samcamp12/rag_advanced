using System.Text.Json;
using FinancialRag.Application.Configuration;
using FinancialRag.Application.Rag;
using FinancialRag.Domain.Abstractions;
using FinancialRag.Infrastructure.Rag;
using Microsoft.Extensions.Options;
using Xunit.Abstractions;

namespace FinancialRag.Tests.Unit;

/// <summary>Opt-in model checks on synthetic facts; no database or user documents are accessed.</summary>
public class DerivedEvidenceLiveTests(ITestOutputHelper output)
{
    [OpenAiLiveFact]
    public async Task Verifier_accepts_cited_arithmetic_but_rejects_wrong_math_and_an_uncited_operand()
    {
        using var http = new HttpClient { BaseAddress = new Uri("https://api.openai.com/"), Timeout = TimeSpan.FromSeconds(120) };
        var model = new OpenAiChatModel(http, Options.Create(new OpenAiOptions {
            ApiKey = Environment.GetEnvironmentVariable("OpenAI__ApiKey"),
            GenerationModel = Environment.GetEnvironmentVariable("OpenAI__GenerationModel")
        }));
        var citations = new[] {
            new { Number = 1, Filename = "example-annual.md", QuotedExcerpt = "Example Corp: revenue for fiscal year 2024 was USD 1,200 thousand." },
            new { Number = 2, Filename = "example-nine-month.md", QuotedExcerpt = "Example Corp: revenue for the first nine months of fiscal year 2024 was USD 900 thousand." }
        };
        foreach (var (amount, includeSecondCitation, supported) in new[] { (300, true, true), (350, true, false), (300, false, false) })
        {
            var selected = includeSecondCitation ? citations : citations[..1];
            var claim = $"Example Corp's Q4 2024 revenue was USD {amount} thousand, calculated as annual revenue minus first-nine-month revenue.";
            var request = JsonSerializer.Serialize(new {
                question = "Using the annual and first-nine-month amounts, what was Example Corp's Q4 2024 revenue?",
                claims = new[] { new AnswerClaim(claim, selected.Select(c => c.Number).ToArray()) },
                citations = selected
            }) + "\nSOURCES (JSON lines):\n" + JsonSerializer.Serialize(citations);
            var verdict = await model.CompleteAsync(new ChatRequest(Grounding.VerificationPrompt, request, VerifyEvidence: true), default);
            output.WriteLine($"amount={amount}, both operands cited={includeSecondCitation}: {verdict.Text}");
            Assert.True(Grounding.IsSupported(verdict.Text) == supported, verdict.Text);
        }
    }
}
