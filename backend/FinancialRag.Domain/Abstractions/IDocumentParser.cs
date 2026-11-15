namespace FinancialRag.Domain.Abstractions;

/// <summary>Parses a source document into structured, page-aware content.</summary>
public interface IDocumentParser
{
    string ParserVersion { get; }

    Task<ParsedDocument> ParseAsync(string filePath, CancellationToken cancellationToken);
}

public sealed record ParsedDocument(int PageCount, IReadOnlyList<ParsedBlock> Blocks);

/// <summary>A text, heading or table block. <see cref="Page"/> is null when provenance is unknown.</summary>
public sealed record ParsedBlock(ParsedBlockKind Kind, string Text, int? Page, string? SectionPath);

public enum ParsedBlockKind
{
    Text,
    Heading,
    Table,
}
