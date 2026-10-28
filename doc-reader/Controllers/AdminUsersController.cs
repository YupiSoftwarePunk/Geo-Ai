using doc_reader.Api.Fixtures;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Accounts;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.DTO.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[ApiExplorerSettings(GroupName = "fixtures")]
[Authorize(Policy = Permissions.ManageUsers)]
[Route("api/admin/users")]
public sealed class AdminUsersController(ApiFixtureResponses fixtures) : ControllerBase
{
    [HttpPut("{userId}/role")]
    [FixtureEndpoint("AdminUsers_SetRole")]
    [EndpointSummary("Заглушка: AdminUsers SetRole")]
    [ProducesResponseType<UserResponse>(200)]
    public IActionResult SetRole([NotEmptyGuid] Guid userId, SetUserRoleRequest request) => fixtures.Respond(HttpContext);
}
