using Microsoft.Extensions.Options;

namespace FinancialRag.Application.Configuration;

public sealed class DatabaseOptions
{
    public string ConnectionString { get; set; } = "";
}

public sealed class OpenAiOptions
{
    public const string SectionName = "OpenAI";

    /// <summary>Optional in M0. Never exposed to the frontend, logs or traces.</summary>
    public string? ApiKey { get; set; }

    public string EmbeddingModel { get; set; } = "text-embedding-3-small";

    public int EmbeddingDimensions { get; set; } = 1536;

    public const string DefaultGenerationModel = "gpt-5.4-mini-2026-03-17";

    /// <summary>Pinned for repeatability; an empty environment override uses the default.</summary>
    public string? GenerationModel { get; set; } = DefaultGenerationModel;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);
}

public sealed class CorsOptions
{
    public const string SectionName = "Cors";

    public string[] AllowedOrigins { get; set; } = [];
}

public sealed class DatabaseOptionsValidator : IValidateOptions<DatabaseOptions>
{
    public ValidateOptionsResult Validate(string? name, DatabaseOptions options) =>
        string.IsNullOrWhiteSpace(options.ConnectionString)
            ? ValidateOptionsResult.Fail(
                "ConnectionStrings:Postgres is not configured. Set the ConnectionStrings__Postgres environment variable (see .env.example).")
            : ValidateOptionsResult.Success;
}

public sealed class OpenAiOptionsValidator : IValidateOptions<OpenAiOptions>
{
    // The chunk embedding column is vector(1536); a different size needs a new column and index profile.
    public const int ChunkVectorDimensions = FinancialRag.Domain.Entities.DocumentChunk.EmbeddingDimensions;

    public ValidateOptionsResult Validate(string? name, OpenAiOptions options)
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(options.EmbeddingModel))
        {
            errors.Add("OpenAI:EmbeddingModel must not be empty.");
        }

        if (options.EmbeddingDimensions != ChunkVectorDimensions)
        {
            errors.Add($"OpenAI:EmbeddingDimensions must be {ChunkVectorDimensions} (the size of the document_chunks.embedding column).");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
