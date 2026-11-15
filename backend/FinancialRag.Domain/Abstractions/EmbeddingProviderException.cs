namespace FinancialRag.Domain.Abstractions;

/// <summary>Raised by embedding providers. Messages must never contain credentials.</summary>
public sealed class EmbeddingProviderException(string message, bool isConfigurationError = false, Exception? inner = null)
    : Exception(message, inner)
{
    /// <summary>True when retrying cannot help until configuration (e.g. the API key) is fixed.</summary>
    public bool IsConfigurationError { get; } = isConfigurationError;
}
