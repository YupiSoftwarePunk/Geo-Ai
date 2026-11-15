using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using doc_reader.Application.DTO.Validation;
namespace doc_reader.Application.DTO.Chats;

// Agent-bound chats are separate from the ordinary chats and pin a configuration version in storage.
public sealed record CreateAgentChatRequest([NotEmptyGuid] Guid AgentId, [StringLength(200)] string? Title = null);

public sealed record AgentChatResponse(
    Guid Id,
    Guid AgentId,
    string Title,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc)
{
    // The chat detail endpoint advertises tools permitted by its pinned and current configuration.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SupportsSamplingAnalysis { get; init; }
}
