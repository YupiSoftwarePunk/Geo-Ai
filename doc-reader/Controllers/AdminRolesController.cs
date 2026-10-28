using doc_reader.Api.Fixtures;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.DTO.Pagination;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[ApiExplorerSettings(GroupName = "fixtures")]
[Authorize(Policy = Permissions.ManageUsers)]
[Route("api/admin/roles")]
public sealed class AdminRolesController(ApiFixtureResponses fixtures) : ControllerBase
{
    [HttpGet]
    [FixtureEndpoint("AdminRoles_List")]
    [EndpointSummary("Заглушка: AdminRoles List")]
    [ProducesResponseType<IReadOnlyList<RoleResponse>>(200)]
    public IActionResult List([FromQuery(Name = "")] ListPageRequest page) => fixtures.Respond(HttpContext);
}
