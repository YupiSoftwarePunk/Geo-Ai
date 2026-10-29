using doc_reader.Api.Fixtures;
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
[ApiExplorerSettings(GroupName = "fixtures")]
[Authorize(Policy = Permissions.ReadAssignedAudit)]
[Route("api/admin/audit-events")]
public sealed class AuditEventsController(ApiFixtureResponses fixtures, AuditService audit, ICurrentUser currentUser) : ControllerBase
{
    [HttpGet]
    [FixtureEndpoint("AuditEvents_List")]
    [EndpointSummary("Заглушка: AuditEvents List")]
    [ProducesResponseType<IReadOnlyList<AuditEventResponse>>(200)]
    public IActionResult List([FromQuery(Name = "")] ListPageRequest page) => fixtures.Respond(HttpContext);

    [HttpGet("{eventId}")]
    [FixtureEndpoint("AuditEvents_Get")]
    [EndpointSummary("Заглушка: AuditEvents Get")]
    [ProducesResponseType<AuditEventResponse>(200)]
    public IActionResult Get([NotEmptyGuid] Guid eventId) => fixtures.Respond(HttpContext);

    [HttpPut("{eventId}/access")]
    [ApiExplorerSettings(GroupName = "v1")]
    [EndpointSummary("Заменить назначения читателей события аудита")]
    [Authorize(Roles = SystemRoles.SystemAdmin)]
    [ProducesResponseType<AccessPolicy>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public async Task<IActionResult> SetAccess([NotEmptyGuid] Guid eventId, SetAuditAccessRequest request, CancellationToken token) =>
        Ok(await audit.ReplaceAccessAsync(currentUser.UserId, eventId, request.Access.UserIds, request.Access.GroupIds, HttpContext.TraceIdentifier, token));
}
