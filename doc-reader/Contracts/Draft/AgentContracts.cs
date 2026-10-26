using System.Text.Json.Serialization;

namespace doc_reader.Contracts.Draft;

// Design contracts for endpoints that do not exist yet. Do not expose as implemented API.
[JsonConverter(typeof(ContractEnumConverter<AgentStatus>))]
public enum AgentStatus
{
    [JsonStringEnumMemberName("draft")] Draft,
    [JsonStringEnumMemberName("active")] Active,
    [JsonStringEnumMemberName("disabled")] Disabled
}

public sealed record AgentResponse(Guid Id, string Name, string Description, AgentStatus Status);

public sealed record AgentModelSettings(
    string Model,
    int? ContextTokens,
    double? Temperature,
    int? MaxOutputTokens);

public sealed record AccessPolicy(
    IReadOnlyList<Guid> UserIds,
    IReadOnlyList<Guid> GroupIds);

public sealed record AgentConfigurationResponse(
    Guid Id,
    string Name,
    string Description,
    AgentStatus Status,
    string SystemInstructions,
    string InstructionsVersion,
    AgentModelSettings Model,
    IReadOnlyList<Guid> KnowledgeSourceIds,
    IReadOnlyList<string> AllowedTools,
    AccessPolicy Access,
    string ResponseFormat,
    Guid UpdatedByUserId,
    DateTimeOffset UpdatedAtUtc);

// The server assigns IDs, instruction versions, author and timestamps.
public sealed record SaveAgentRequest(
    string Name,
    string Description,
    AgentStatus Status,
    string SystemInstructions,
    AgentModelSettings Model,
    IReadOnlyList<Guid> KnowledgeSourceIds,
    IReadOnlyList<string> AllowedTools,
    AccessPolicy Access,
    string ResponseFormat);

// Separate from the existing CreateChatRequest until agent selection is implemented.
public sealed record CreateAgentChatRequest(Guid AgentId, string? Title = null);

public sealed record AgentChatResponse(
    Guid Id,
    Guid AgentId,
    string Title,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed record RenameChatRequest(string Title);

// Structured citations for a future message contract. Existing messages keep string[] sources.
public sealed record DocumentCitation(
    Guid DocumentId,
    string FileName,
    string? Version,
    DateTimeOffset? ModifiedAtUtc,
    int? PageNumber,
    string? Section);
