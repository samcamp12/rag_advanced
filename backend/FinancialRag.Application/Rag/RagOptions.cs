using Microsoft.Extensions.Options;

namespace FinancialRag.Application.Rag;

public sealed class RagOptions
{
    public const string SectionName = "Rag";
    public int CandidateK { get; set; } = 20;
    public int FinalK { get; set; } = 8;
    public int ContextBudgetTokens { get; set; } = 8000;
    public int MaxOutputTokens { get; set; } = 1800;
    // Estimates for the pinned default only, not an invoice. Custom models have no inferred pricing.
    public decimal InputUsdPerMillion { get; set; } = 0.75m;
    public decimal OutputUsdPerMillion { get; set; } = 4.50m;
    public string PricedModel { get; set; } = Configuration.OpenAiOptions.DefaultGenerationModel;
    public string PricingVersion { get; set; } = "openai-standard-2026-11-16";
}

public sealed class RagOptionsValidator : IValidateOptions<RagOptions>
{
    public ValidateOptionsResult Validate(string? name, RagOptions o) =>
        o.CandidateK is < 1 or > 100 || o.FinalK < 1 || o.FinalK > o.CandidateK
        || o.ContextBudgetTokens is < 100 or > 20000 || o.MaxOutputTokens is < 100 or > 8000
        || o.InputUsdPerMillion < 0 || o.OutputUsdPerMillion < 0
            ? ValidateOptionsResult.Fail("Rag requires 1 <= FinalK <= CandidateK <= 100, context budget 100–20000, output 100–8000, and nonnegative prices.")
            : ValidateOptionsResult.Success;
}
