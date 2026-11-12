using doc_reader.Api.Errors;
using doc_reader.Api.Pagination;
using doc_reader.Application.Contracts;
using doc_reader.Application.Services;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Agents;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Validation;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Options;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController, Authorize(Policy = Permissions.ManageAgents), Route("api/admin/agents")]
public sealed class AdminAgentsController(AgentConfigurationService agents, ICurrentUser currentUser, PaginationOptions pagination) : ControllerBase
{
    public sealed record CreateProfileRequest(AgentModelSettings Model, IReadOnlyList<Guid> KnowledgeSourceIds, AccessPolicy Access);

    [HttpPost("profiles/{profile}")]
    [EndpointSummary("Создать черновик агента из профиля с явно указанными источниками и назначениями")]
    [ProducesResponseType<AgentConfigurationResponse>(201)]
    [ProducesResponseType<ApiErrorResponse>(400)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public async Task<IActionResult> CreateProfile(string profile, CreateProfileRequest request, CancellationToken token)
    {
        if (request.Model is null || request.KnowledgeSourceIds is null || request.Access is null)
            return ApiErrors.ToResult(HttpContext, ApiErrors.ValidationFailed);
        SaveAgentRequest configuration;
        try { configuration = AgentProfileTemplates.Create(profile, request.Model, request.KnowledgeSourceIds, request.Access); }
        catch (ArgumentException) { return ApiErrors.ToResult(HttpContext, ApiErrors.ValidationFailed); }
        var version = await agents.SaveAsync(currentUser.UserId, null, configuration, HttpContext.TraceIdentifier, token);
        return CreatedAtAction(nameof(Get), new { agentId = version.AgentId }, AgentConfigurationService.ToConfiguration(version));
    }

    [HttpPut("{agentId}/access")]
    [EndpointSummary("Заменить назначения пользователей и групп агенту")]
    [ProducesResponseType<AccessPolicy>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public async Task<IActionResult> SetAccess([NotEmptyGuid] Guid agentId, SetResourceAccessRequest request, CancellationToken token)
    {
        var version = await agents.ReplaceAccessAsync(currentUser.UserId, agentId, request.Access.UserIds, request.Access.GroupIds, HttpContext.TraceIdentifier, token, request.ExpectedAccess?.ToState());
        return Ok(new AccessPolicy(version.UserIds, version.GroupIds));
    }

    [HttpGet]
    [EndpointSummary("Получить страницу последних конфигураций агентов")]
    [ProducesResponseType<IReadOnlyList<AgentConfigurationResponse>>(200)]
    public async Task<IActionResult> List([FromQuery(Name = "")] ListPageRequest page, CancellationToken token)
    {
        var result = await agents.ListAsync(currentUser.UserId, page, pagination, token);
        Response.SetPage(result);
        return Ok(result.Items);
    }

    [HttpPost]
    [EndpointSummary("Создать агента и первую версию конфигурации")]
    [ProducesResponseType<AgentConfigurationResponse>(201)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public async Task<IActionResult> Create(SaveAgentRequest request, CancellationToken token)
    {
        var version = await agents.SaveAsync(currentUser.UserId, null, request, HttpContext.TraceIdentifier, token);
        return CreatedAtAction(nameof(Get), new { agentId = version.AgentId }, AgentConfigurationService.ToConfiguration(version));
    }

    [HttpGet("{agentId}")]
    [EndpointSummary("Получить последнюю конфигурацию агента")]
    [ProducesResponseType<AgentConfigurationResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> Get([NotEmptyGuid] Guid agentId, CancellationToken token)
    {
        var result = await agents.GetAsync(currentUser.UserId, agentId, token);
        return result is null ? ApiErrors.ToResult(HttpContext, ApiErrors.NotFound) : Ok(result);
    }

    [HttpPut("{agentId}")]
    [EndpointSummary("Сохранить новую версию конфигурации агента")]
    [ProducesResponseType<AgentConfigurationResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public async Task<IActionResult> Update([NotEmptyGuid] Guid agentId, SaveAgentRequest request, CancellationToken token)
    {
        try { return Ok(AgentConfigurationService.ToConfiguration(await agents.SaveAsync(currentUser.UserId, agentId, request, HttpContext.TraceIdentifier, token))); }
        catch (AgentInUseException) { return ApiErrors.ToResult(HttpContext, ApiErrors.Conflict); }
    }

    [HttpDelete("{agentId}")]
    [EndpointSummary("Удалить агента без диалогов, сохранив аудит")]
    [ProducesResponseType(204)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public async Task<IActionResult> Delete([NotEmptyGuid] Guid agentId, CancellationToken token)
    {
        try { return await agents.DeleteAsync(currentUser.UserId, agentId, HttpContext.TraceIdentifier, token) ? NoContent() : ApiErrors.ToResult(HttpContext, ApiErrors.NotFound); }
        catch (AgentInUseException) { return ApiErrors.ToResult(HttpContext, ApiErrors.Conflict); }
    }

    [HttpGet("{agentId}/versions")]
    [EndpointSummary("Получить страницу версий агента от новых к старым")]
    [ProducesResponseType<IReadOnlyList<AgentVersionResponse>>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> Versions([NotEmptyGuid] Guid agentId, [FromQuery(Name = "")] ListPageRequest page, CancellationToken token)
    {
        var result = await agents.ListVersionsAsync(currentUser.UserId, agentId, page, pagination, token);
        if (result is null) return ApiErrors.ToResult(HttpContext, ApiErrors.NotFound);
        Response.SetPage(result);
        return Ok(result.Items);
    }

    [HttpGet("{agentId}/versions/{versionId}")]
    [EndpointSummary("Получить конкретную версию указанного агента")]
    [ProducesResponseType<AgentVersionResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> GetVersion([NotEmptyGuid] Guid agentId, [NotEmptyGuid] Guid versionId, CancellationToken token)
    {
        var result = await agents.GetVersionAsync(currentUser.UserId, agentId, versionId, token);
        return result is null ? ApiErrors.ToResult(HttpContext, ApiErrors.NotFound) : Ok(result);
    }
}
