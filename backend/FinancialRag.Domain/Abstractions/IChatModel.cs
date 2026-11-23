namespace FinancialRag.Domain.Abstractions;

public interface IChatModel
{
    string Model { get; }

    Task<ChatCompletion> CompleteAsync(ChatRequest request, CancellationToken cancellationToken);
}

public sealed record ChatRequest(string SystemPrompt, string UserPrompt, int MaxOutputTokens = 1800,
    bool VerifyEvidence = false);

public sealed record ChatCompletion(string Text, int InputTokens, int OutputTokens, string? ResponseId = null, string? ActualModel = null);

/// <summary>Only safe, credential-free messages may cross the application boundary.</summary>
public sealed class ChatModelException(string message, bool isConfigurationError = false) : Exception(message)
{
    public bool IsConfigurationError { get; } = isConfigurationError;
}
