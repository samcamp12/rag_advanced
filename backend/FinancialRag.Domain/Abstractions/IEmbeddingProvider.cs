namespace FinancialRag.Domain.Abstractions;

public interface IEmbeddingProvider
{
    string Model { get; }

    int Dimensions { get; }

    Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> inputs, CancellationToken cancellationToken);
}
