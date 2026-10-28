using doc_reader.Api.Fixtures;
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
public sealed class AuditEventsController(ApiFixtureResponses fixtures) : ControllerBase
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
    [FixtureEndpoint("AuditEvents_SetAccess")]
    [EndpointSummary("Заглушка: AuditEvents SetAccess")]
    [Authorize(Roles = SystemRoles.SystemAdmin)]
    [ProducesResponseType<AuditEventResponse>(200)]
    public IActionResult SetAccess([NotEmptyGuid] Guid eventId, SetAuditAccessRequest request) => fixtures.Respond(HttpContext);
}
