using doc_reader.Api.Fixtures;
using doc_reader.Api.Errors;
using doc_reader.Application.Contracts;
using doc_reader.Application.Services;
using doc_reader.Application.DTO.Errors;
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
public sealed class AdminGroupsController(ApiFixtureResponses fixtures, GroupMembershipService membership, ICurrentUser currentUser) : ControllerBase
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
    [ApiExplorerSettings(GroupName = "v1")]
    [EndpointSummary("Заменить состав существующей группы")]
    [ProducesResponseType<GroupResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> SetMembers([NotEmptyGuid] Guid groupId, SetGroupMembersRequest request, CancellationToken token)
    {
        try { await membership.ReplaceMembersAsync(currentUser.UserId, groupId, request.UserIds, HttpContext.TraceIdentifier, token); }
        catch (KeyNotFoundException) { return ApiErrors.ToResult(HttpContext, ApiErrors.NotFound); }
        var group = await membership.FindGroupAsync(currentUser.UserId, groupId, token);
        return group is null ? ApiErrors.ToResult(HttpContext, ApiErrors.NotFound) : Ok(group);
    }
}
