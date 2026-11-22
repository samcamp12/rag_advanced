namespace FinancialRag.Domain.Entities;

public class Conversation
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public required string Title { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Immutable per-turn snapshot; source IDs remain version-specific after replacement.</summary>
public class RagRun
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid ConversationId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public required string Snapshot { get; set; }
}
