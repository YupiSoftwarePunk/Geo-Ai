using doc_reader.Api.Fixtures;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Administration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[ApiExplorerSettings(GroupName = "fixtures")]
[Authorize(Policy = Permissions.ManageSettings)]
[Route("api/admin/settings")]
public sealed class AdminSettingsController(ApiFixtureResponses fixtures) : ControllerBase
{
    [HttpGet]
    [FixtureEndpoint("AdminSettings_Get")]
    [EndpointSummary("Заглушка: AdminSettings Get")]
    [ProducesResponseType<SystemSettingsResponse>(200)]
    public IActionResult Get() => fixtures.Respond(HttpContext);

    [HttpPut]
    [FixtureEndpoint("AdminSettings_Update")]
    [EndpointSummary("Заглушка: AdminSettings Update")]
    [ProducesResponseType<SystemSettingsResponse>(200)]
    public IActionResult Update(SaveSystemSettingsRequest request) => fixtures.Respond(HttpContext);
}
