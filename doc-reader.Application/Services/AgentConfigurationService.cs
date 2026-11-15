using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Agents;
using doc_reader.Domain.Entities;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.Models;
using doc_reader.Application.Options;
using System.Globalization;

namespace doc_reader.Application.Services;

public sealed class AgentConfigurationService(IAgentConfigurationStore store, PromptInputLimits? inputLimits = null)
{
    public async Task<PageResult<AgentConfigurationResponse>> ListAsync(Guid actorId, ListPageRequest page, PaginationOptions pagination, CancellationToken token)
    {
        var limit = pagination.GetLimit(page.Limit);
        var versions = await store.ListForAdministrationAsync(actorId, page.Offset, limit + 1, token);
        return PageResult.FromOffset(versions.Select(ToConfiguration).ToArray(), limit, page.Offset);
    }

    public async Task<AgentConfigurationResponse?> GetAsync(Guid actorId, Guid agentId, CancellationToken token)
    {
        var version = await store.FindForAdministrationAsync(actorId, agentId, null, token);
        return version is null ? null : ToConfiguration(version);
    }

    public async Task<AgentVersionResponse?> GetVersionAsync(Guid actorId, Guid agentId, Guid versionId, CancellationToken token)
    {
        var version = await store.FindForAdministrationAsync(actorId, agentId, versionId, token);
        return version is null ? null : new(version.Id, ToConfiguration(version));
    }

    public async Task<PageResult<AgentVersionResponse>?> ListVersionsAsync(Guid actorId, Guid agentId, ListPageRequest page, PaginationOptions pagination, CancellationToken token)
    {
        var limit = pagination.GetLimit(page.Limit);
        var versions = await store.ListVersionsAsync(actorId, agentId, page.Offset, limit + 1, token);
        return versions is null ? null : PageResult.FromOffset(versions.Select(version => new AgentVersionResponse(version.Id, ToConfiguration(version))).ToArray(), limit, page.Offset);
    }

    public Task<bool> DeleteAsync(Guid actorId, Guid agentId, string requestId, CancellationToken token)
    {
        if (actorId == Guid.Empty || agentId == Guid.Empty || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64) throw new ArgumentException("Invalid agent deletion.");
        return store.DeleteAsync(actorId, agentId, requestId, token);
    }

    public static AgentConfigurationResponse ToConfiguration(AgentVersion version) => new(
        version.AgentId, version.Name, version.Description, version.Status switch
        {
            AgentState.Active => AgentStatus.Active,
            AgentState.Draft => AgentStatus.Draft,
            _ => AgentStatus.Disabled
        }, version.SystemInstructions, version.Number.ToString(CultureInfo.InvariantCulture),
        new(version.Model, version.ContextTokens, version.Temperature, version.MaxOutputTokens),
        version.KnowledgeSources.Select(source => source.KnowledgeSourceId).Order().ToArray(), version.AllowedTools,
        new(version.UserIds, version.GroupIds), version.ResponseFormat, version.UpdatedByUserId, version.UpdatedAtUtc);

    public async Task<PageResult<AgentResponse>> ListAvailableAsync(Guid userId, ListPageRequest page, PaginationOptions pagination, CancellationToken token)
    {
        var limit = pagination.GetLimit(page.Limit);
        return PageResult.FromOffset(await store.ListAvailableAsync(userId, page.Offset, limit + 1, token), limit, page.Offset);
    }

    public async Task<AgentResponse?> GetAvailableAsync(Guid userId, Guid agentId, CancellationToken token)
    {
        var version = await store.GetAvailableAsync(userId, agentId, token);
        return version is null ? null : new AgentResponse(version.AgentId, version.Name, version.Description, version.Status switch
        {
            AgentState.Active => AgentStatus.Active,
            AgentState.Draft => AgentStatus.Draft,
            _ => AgentStatus.Disabled
        });
    }

    public Task<AgentVersion> ReplaceAccessAsync(Guid actorId, Guid agentId, IReadOnlyCollection<Guid> users,
        IReadOnlyCollection<Guid> groups, string requestId, CancellationToken token, AccessAssignmentState? expectedAccess = null)
    {
        expectedAccess?.Validate();
        if (actorId == Guid.Empty || agentId == Guid.Empty || users is null || groups is null ||
            users.Concat(groups).Any(id => id == Guid.Empty) || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64)
            throw new ArgumentException("Invalid agent assignment.");
        return store.ReplaceAccessAsync(actorId, agentId, users.Distinct().Order().ToArray(), groups.Distinct().Order().ToArray(), requestId, token, expectedAccess);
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

        inputLimits?.Validate("", request.Model.ContextTokens, request.Model.MaxOutputTokens);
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
            RequiresDocumentGrounding = request.RequiresDocumentGrounding,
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
