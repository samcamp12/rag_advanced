namespace FinancialRag.Domain.Abstractions;

public interface IChatModel
{
    string Model { get; }

    Task<ChatCompletion> CompleteAsync(ChatRequest request, CancellationToken cancellationToken);
}

public sealed record ChatRequest(string SystemPrompt, string UserPrompt);

public sealed record ChatCompletion(string Text, int InputTokens, int OutputTokens);
