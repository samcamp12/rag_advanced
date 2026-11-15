namespace FinancialRag.Domain.Abstractions;

public interface IRagEvaluator
{
    Task<EvaluationScore> EvaluateAsync(EvaluationCase testCase, EvaluationOutput output, CancellationToken cancellationToken);
}

public sealed record EvaluationCase(
    string CaseId,
    string Question,
    string? ExpectedAnswer,
    IReadOnlyList<Guid> RelevantDocumentIds,
    bool Answerable);

public sealed record EvaluationOutput(
    string Answer,
    IReadOnlyList<RetrievalHit> RetrievedHits,
    IReadOnlyList<Guid> CitedChunkIds);

public sealed record EvaluationScore(IReadOnlyDictionary<string, double> Metrics);
