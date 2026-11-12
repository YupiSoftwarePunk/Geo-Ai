using doc_reader.Domain.Entities;

namespace doc_reader.Application.Models;

public sealed record AgentConversation(Chat Chat, AgentVersion Version);
public sealed record AgentGenerationSettings(string Model, string SystemInstructions, string ResponseFormat,
    int? ContextTokens, double? Temperature, int? MaxOutputTokens, bool RequireDomainEvidenceChecks = false,
    System.Text.Json.JsonElement? SamplingResult = null);
