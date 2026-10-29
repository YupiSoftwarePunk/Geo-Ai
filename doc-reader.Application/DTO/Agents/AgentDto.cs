using doc_reader.Application.DTO.Serialization;
using System.Text.Json.Serialization;
using System.ComponentModel.DataAnnotations;
using doc_reader.Application.DTO.Validation;

namespace doc_reader.Application.DTO.Agents;

// Agent DTOs. Endpoint implementation status is documented in DTO/README.md.
[JsonConverter(typeof(StringEnumConverter<AgentStatus>))]
public enum AgentStatus
{
    [JsonStringEnumMemberName("draft")] Draft,
    [JsonStringEnumMemberName("active")] Active,
    [JsonStringEnumMemberName("disabled")] Disabled
}

public sealed record AgentResponse(Guid Id, string Name, string Description, AgentStatus Status);
public sealed record AgentVersionResponse(Guid Id, AgentConfigurationResponse Configuration);

public sealed record AgentModelSettings(
    string Model,
    int? ContextTokens,
    double? Temperature,
    int? MaxOutputTokens);

public sealed record AccessPolicy(
    [Required, NonEmptyGuids] IReadOnlyList<Guid> UserIds,
    [Required, NonEmptyGuids] IReadOnlyList<Guid> GroupIds);

public sealed record SetResourceAccessRequest([Required] AccessPolicy Access);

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

