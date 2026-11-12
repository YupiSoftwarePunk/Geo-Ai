using doc_reader.Application.Models;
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
    [Required] string Model,
    [Range(1, int.MaxValue)] int? ContextTokens,
    double? Temperature,
    [Range(1, int.MaxValue)] int? MaxOutputTokens) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (Temperature is double value && (!double.IsFinite(value) || value < 0)) yield return new("Invalid temperature.", [nameof(Temperature)]);
    }
}

public sealed record AccessPolicy(
    [Required, NonEmptyGuids] IReadOnlyList<Guid> UserIds,
    [Required, NonEmptyGuids] IReadOnlyList<Guid> GroupIds)
{
    public AccessAssignmentState ToState() => new(UserIds, GroupIds);
}

public sealed record SetResourceAccessRequest([Required] AccessPolicy Access)
{
    public AccessPolicy? ExpectedAccess { get; init; }
}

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
    [Required] string Name,
    [Required(AllowEmptyStrings = true)] string Description,
    [property: JsonRequired] AgentStatus Status,
    [Required(AllowEmptyStrings = true)] string SystemInstructions,
    [Required] AgentModelSettings Model,
    [Required, NonEmptyGuids] IReadOnlyList<Guid> KnowledgeSourceIds,
    [Required] IReadOnlyList<string> AllowedTools,
    [Required] AccessPolicy Access,
    [Required] string ResponseFormat) : IValidatableObject
{
    // An administrator may enable grounding. Existing protected agents cannot be downgraded.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool RequiresDocumentGrounding { get; init; }
    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (AllowedTools?.Any(string.IsNullOrWhiteSpace) == true) yield return new("Invalid tool name.", [nameof(AllowedTools)]);
    }
}
