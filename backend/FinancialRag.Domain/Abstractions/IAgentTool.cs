using System.Text.Json;

namespace FinancialRag.Domain.Abstractions;

/// <summary>A server-side, allowlisted, read-only tool callable by the agent.</summary>
public interface IAgentTool
{
    string Name { get; }

    string Description { get; }

    /// <summary>JSON schema describing the strict arguments object.</summary>
    JsonElement ArgumentsSchema { get; }

    Task<AgentToolResult> ExecuteAsync(AgentToolContext context, JsonElement arguments, CancellationToken cancellationToken);
}

/// <summary>Authorization scope supplied by the backend, never by the model.</summary>
public sealed record AgentToolContext(Guid OrganizationId, Guid? UserId);

public sealed record AgentToolResult(bool Success, string Content);
