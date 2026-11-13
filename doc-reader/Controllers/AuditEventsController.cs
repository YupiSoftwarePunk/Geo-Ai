using doc_reader.Api.Errors;
using doc_reader.Api.Pagination;
using doc_reader.Application.Options;
using doc_reader.Application.Models;
using doc_reader.Application.Contracts;
using doc_reader.Application.Services;
using doc_reader.Application.DTO.Agents;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.Authorization;
using doc_reader.Domain.Authorization;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[Authorize(Policy = Permissions.ReadAssignedAudit)]
[Route("api/admin/audit-events")]
public sealed class AuditEventsController(AuditService audit, ICurrentUser currentUser, PaginationOptions pagination) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Получить страницу назначенных событий аудита")]
    [ProducesResponseType<IReadOnlyList<AuditEventResponse>>(200)]
    public async Task<IActionResult> List([FromQuery(Name = "")] ListPageRequest page, [FromQuery(Name = "")] AuditEventFilter filter, CancellationToken token)
    {
        try
        {
            var result = await audit.ListAsync(currentUser.UserId, page, pagination, token, filter);
            Response.SetPage(result); return Ok(result.Items);
        }
        catch (ArgumentException) { return ApiErrors.ToResult(HttpContext, ApiErrors.ValidationFailed); }
    }

    [HttpGet("{eventId}")]
    [EndpointSummary("Получить событие с текущим назначением аудита")]
    [ProducesResponseType<AuditEventResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> Get([NotEmptyGuid] Guid eventId, CancellationToken token)
    {
        var entry = await audit.GetAsync(currentUser.UserId, eventId, token);
        return entry is null ? ApiErrors.ToResult(HttpContext, ApiErrors.NotFound) : Ok(entry);
    }

    [HttpPut("{eventId}/access")]
    [ApiExplorerSettings(GroupName = "v1")]
    [EndpointSummary("Заменить назначения читателей события аудита")]
    [Authorize(Roles = SystemRoles.SystemAdmin)]
    [ProducesResponseType<AccessPolicy>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public async Task<IActionResult> SetAccess([NotEmptyGuid] Guid eventId, SetAuditAccessRequest request, CancellationToken token) =>
        Ok(await audit.ReplaceAccessAsync(currentUser.UserId, eventId, request.Access.UserIds, request.Access.GroupIds, HttpContext.TraceIdentifier, token, request.ExpectedAccess?.ToState()));
}
