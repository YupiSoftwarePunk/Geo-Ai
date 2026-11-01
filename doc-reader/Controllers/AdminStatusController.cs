using doc_reader.Api.Fixtures;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Administration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[ApiExplorerSettings(GroupName = "fixtures")]
[Authorize(Policy = Permissions.ManageSettings)]
[Route("api/admin/status")]
public sealed class AdminStatusController(ApiFixtureResponses fixtures) : ControllerBase
{
    [HttpGet]
    [FixtureEndpoint("AdminStatus_Get")]
    [EndpointSummary("Заглушка: AdminStatus Get")]
    [ProducesResponseType<SystemStatusResponse>(200)]
    public IActionResult Get() => fixtures.Respond(HttpContext);
}
