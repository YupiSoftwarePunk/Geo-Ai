using doc_reader.Api.Errors;
using doc_reader.Api.Pagination;
using doc_reader.Application.Contracts;
using doc_reader.Application.Services;
using doc_reader.Application.DTO.Agents;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.Authorization;
using doc_reader.Domain.Authorization;
using doc_reader.Application.DTO.KnowledgeSources;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Validation;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Options;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController, Authorize(Policy = Permissions.ManageAssignedKnowledge), Route("api/admin/knowledge-sources")]
public sealed class AdminKnowledgeSourcesController(KnowledgeSourceService sources, ICurrentUser currentUser, PaginationOptions pagination) : ControllerBase
{
    [HttpPut("{sourceId}/access")]
    [Authorize(Roles = SystemRoles.SystemAdmin)]
    [EndpointSummary("Заменить назначения управляющих источником знаний")]
    [ProducesResponseType<AccessPolicy>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public async Task<IActionResult> SetAccess([NotEmptyGuid] Guid sourceId, SetResourceAccessRequest request, CancellationToken token) =>
        Ok(await sources.ReplaceAccessAsync(currentUser.UserId, sourceId, request.Access.UserIds, request.Access.GroupIds, HttpContext.TraceIdentifier, token, request.ExpectedAccess?.ToState()));

    [HttpGet]
    [EndpointSummary("Получить страницу назначенных источников знаний")]
    [ProducesResponseType<IReadOnlyList<KnowledgeSourceResponse>>(200)]
    public async Task<IActionResult> List([FromQuery(Name = "")] ListPageRequest page, CancellationToken token)
    {
        var result = await sources.ListAsync(currentUser.UserId, page, pagination, token);
        Response.SetPage(result);
        return Ok(result.Items);
    }

    [HttpPost]
    [Authorize(Roles = SystemRoles.SystemAdmin)]
    [EndpointSummary("Создать источник знаний с явными назначениями")]
    [ProducesResponseType<KnowledgeSourceResponse>(201)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public async Task<IActionResult> Create(SaveKnowledgeSourceRequest request, CancellationToken token)
    {
        var source = await sources.SaveAsync(currentUser.UserId, null, request.Name, request.Description, request.IsEnabled,
            request.Access.UserIds, request.Access.GroupIds, HttpContext.TraceIdentifier, token);
        return CreatedAtAction(nameof(Get), new { sourceId = source.Id }, KnowledgeSourceService.ToResponse(source));
    }

    [HttpGet("{sourceId}")]
    [EndpointSummary("Получить назначенный источник знаний")]
    [ProducesResponseType<KnowledgeSourceResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> Get([NotEmptyGuid] Guid sourceId, CancellationToken token)
    {
        var source = await sources.GetAsync(currentUser.UserId, sourceId, token);
        return source is null ? ApiErrors.ToResult(HttpContext, ApiErrors.NotFound) : Ok(source);
    }

    [HttpPut("{sourceId}")]
    [EndpointSummary("Изменить назначенный источник без изменения его ACL")]
    [ProducesResponseType<KnowledgeSourceResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public async Task<IActionResult> Update([NotEmptyGuid] Guid sourceId, UpdateKnowledgeSourceRequest request, CancellationToken token)
    {
        try { return Ok(KnowledgeSourceService.ToResponse(await sources.UpdateAsync(currentUser.UserId, sourceId, request.Name, request.Description, request.IsEnabled, HttpContext.TraceIdentifier, token))); }
        catch (ResourceAccessDeniedException) { return ApiErrors.ToResult(HttpContext, ApiErrors.NotFound); }
    }

    [HttpDelete("{sourceId}")]
    [Authorize(Roles = SystemRoles.SystemAdmin)]
    [EndpointSummary("Удалить назначенный источник без ссылок из доменных данных")]
    [ProducesResponseType(204)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public async Task<IActionResult> Delete([NotEmptyGuid] Guid sourceId, CancellationToken token)
    {
        try { return await sources.DeleteAsync(currentUser.UserId, sourceId, HttpContext.TraceIdentifier, token) ? NoContent() : ApiErrors.ToResult(HttpContext, ApiErrors.NotFound); }
        catch (ResourceAccessDeniedException) { return ApiErrors.ToResult(HttpContext, ApiErrors.NotFound); }
        catch (KnowledgeSourceInUseException) { return ApiErrors.ToResult(HttpContext, ApiErrors.Conflict); }
    }
}
