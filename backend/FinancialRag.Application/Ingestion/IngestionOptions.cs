namespace FinancialRag.Application.Ingestion;

public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>Absolute directory for original uploads. Must be shared by the API and the worker.</summary>
    public string? RootPath { get; set; }

    /// <summary>Resolved root; defaults to a per-user folder outside any web root.</summary>
    public string ResolvedRoot => !string.IsNullOrWhiteSpace(RootPath)
        ? Path.GetFullPath(RootPath)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FinancialRag", "storage");
}

public sealed class IngestionOptions
{
    public const string SectionName = "Ingestion";

    public long MaxUploadBytes { get; set; } = 10 * 1024 * 1024;
    public int ChunkSizeTokens { get; set; } = 600;
    public int ChunkOverlapTokens { get; set; } = 100;
    public int EmbeddingBatchSize { get; set; } = 64;
    public int MaxAttempts { get; set; } = 3;
    public int LeaseSeconds { get; set; } = 300;
    public int PollIntervalSeconds { get; set; } = 2;
}

public sealed class IngestionOptionsValidator : Microsoft.Extensions.Options.IValidateOptions<IngestionOptions>
{
    public Microsoft.Extensions.Options.ValidateOptionsResult Validate(string? name, IngestionOptions o)
    {
        var errors = new List<string>();
        if (o.MaxUploadBytes < 1) errors.Add("Ingestion:MaxUploadBytes must be positive.");
        if (o.ChunkSizeTokens < 50) errors.Add("Ingestion:ChunkSizeTokens must be at least 50.");
        if (o.ChunkOverlapTokens < 0 || o.ChunkOverlapTokens >= o.ChunkSizeTokens)
            errors.Add("Ingestion:ChunkOverlapTokens must be >= 0 and smaller than ChunkSizeTokens.");
        if (o.EmbeddingBatchSize is < 1 or > 2048) errors.Add("Ingestion:EmbeddingBatchSize must be between 1 and 2048.");
        if (o.MaxAttempts < 1) errors.Add("Ingestion:MaxAttempts must be at least 1.");
        if (o.LeaseSeconds < 30) errors.Add("Ingestion:LeaseSeconds must be at least 30.");
        if (o.PollIntervalSeconds < 1) errors.Add("Ingestion:PollIntervalSeconds must be at least 1.");
        return errors.Count == 0
            ? Microsoft.Extensions.Options.ValidateOptionsResult.Success
            : Microsoft.Extensions.Options.ValidateOptionsResult.Fail(errors);
    }
}
