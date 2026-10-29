using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Agents;
using doc_reader.Domain.Entities;

namespace doc_reader.Application.Services;

public sealed class AgentConfigurationService(IAgentConfigurationStore store)
{
    public Task<AgentVersion> ReplaceAccessAsync(Guid actorId, Guid agentId, IReadOnlyCollection<Guid> users,
        IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token)
    {
        if (actorId == Guid.Empty || agentId == Guid.Empty || users is null || groups is null ||
            users.Concat(groups).Any(id => id == Guid.Empty) || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid agent assignment.");
        return store.ReplaceAccessAsync(actorId, agentId, users.Distinct().Order().ToArray(), groups.Distinct().Order().ToArray(), requestId, token);
    }

    public Task<AgentVersion> SaveAsync(Guid actorId, Guid? agentId, SaveAgentRequest request, string requestId, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (actorId == Guid.Empty || agentId == Guid.Empty || string.IsNullOrWhiteSpace(request.Name) ||
            request.Description is null || request.SystemInstructions is null || string.IsNullOrWhiteSpace(request.ResponseFormat) ||
            request.Model is null || string.IsNullOrWhiteSpace(request.Model.Model) || !Enum.IsDefined(request.Status) ||
            request.Model.ContextTokens is <= 0 || request.Model.MaxOutputTokens is <= 0 ||
            request.Model.Temperature is double temperature && (!double.IsFinite(temperature) || temperature < 0) ||
            request.KnowledgeSourceIds is null || request.AllowedTools is null || request.Access?.UserIds is null || request.Access.GroupIds is null ||
            request.KnowledgeSourceIds.Concat(request.Access.UserIds).Concat(request.Access.GroupIds).Any(id => id == Guid.Empty) ||
            request.AllowedTools.Any(string.IsNullOrWhiteSpace) || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid agent configuration.");

        return store.SaveAsync(actorId, agentId, new AgentVersion
        {
            Name = request.Name.Trim(),
            Description = request.Description,
            Status = request.Status switch
            {
                AgentStatus.Draft => AgentState.Draft,
                AgentStatus.Active => AgentState.Active,
                AgentStatus.Disabled => AgentState.Disabled,
                _ => throw new ArgumentException("Invalid agent status.")
            },
            SystemInstructions = request.SystemInstructions,
            Model = request.Model.Model.Trim(),
            ContextTokens = request.Model.ContextTokens,
            Temperature = request.Model.Temperature,
            MaxOutputTokens = request.Model.MaxOutputTokens,
            ResponseFormat = request.ResponseFormat,
            AllowedTools = request.AllowedTools.Distinct().Order().ToArray(),
            UserIds = request.Access.UserIds.Distinct().Order().ToArray(),
            GroupIds = request.Access.GroupIds.Distinct().Order().ToArray(),
            KnowledgeSources = request.KnowledgeSourceIds.Distinct().Order().Select(id => new AgentVersionKnowledgeSource { KnowledgeSourceId = id }).ToList()
        }, requestId, token);
    }
}
