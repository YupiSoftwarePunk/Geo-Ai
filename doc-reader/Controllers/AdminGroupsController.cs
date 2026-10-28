using doc_reader.Api.Fixtures;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[ApiExplorerSettings(GroupName = "fixtures")]
[Authorize(Policy = Permissions.ManageUsers)]
[Route("api/admin/groups")]
public sealed class AdminGroupsController(ApiFixtureResponses fixtures) : ControllerBase
{
    [HttpGet]
    [FixtureEndpoint("AdminGroups_List")]
    [EndpointSummary("Заглушка: AdminGroups List")]
    [ProducesResponseType<IReadOnlyList<GroupResponse>>(200)]
    public IActionResult List([FromQuery(Name = "")] ListPageRequest page) => fixtures.Respond(HttpContext);

    [HttpPost]
    [FixtureEndpoint("AdminGroups_Create")]
    [EndpointSummary("Заглушка: AdminGroups Create")]
    [ProducesResponseType<GroupResponse>(201)]
    public IActionResult Create(SaveGroupRequest request) => fixtures.Respond(HttpContext);

    [HttpGet("{groupId}")]
    [FixtureEndpoint("AdminGroups_Get")]
    [EndpointSummary("Заглушка: AdminGroups Get")]
    [ProducesResponseType<GroupResponse>(200)]
    public IActionResult Get([NotEmptyGuid] Guid groupId) => fixtures.Respond(HttpContext);

    [HttpPut("{groupId}")]
    [FixtureEndpoint("AdminGroups_Update")]
    [EndpointSummary("Заглушка: AdminGroups Update")]
    [ProducesResponseType<GroupResponse>(200)]
    public IActionResult Update([NotEmptyGuid] Guid groupId, SaveGroupRequest request) => fixtures.Respond(HttpContext);

    [HttpDelete("{groupId}")]
    [FixtureEndpoint("AdminGroups_Delete")]
    [EndpointSummary("Заглушка: AdminGroups Delete")]
    [ProducesResponseType(204)]
    public IActionResult Delete([NotEmptyGuid] Guid groupId) => fixtures.Respond(HttpContext);

    [HttpPut("{groupId}/members")]
    [FixtureEndpoint("AdminGroups_SetMembers")]
    [EndpointSummary("Заглушка: AdminGroups SetMembers")]
    [ProducesResponseType<GroupResponse>(200)]
    public IActionResult SetMembers([NotEmptyGuid] Guid groupId, SetGroupMembersRequest request) => fixtures.Respond(HttpContext);
}
