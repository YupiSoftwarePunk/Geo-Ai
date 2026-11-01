using doc_reader.Api.Pagination;
using doc_reader.Application.Contracts;
using doc_reader.Application.Services;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.DTO.Pagination;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[Authorize(Policy = Permissions.ManageUsers)]
[Route("api/admin/roles")]
public sealed class AdminRolesController(IdentityCatalogService catalog, ICurrentUser currentUser) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Получить страницу справочника ролей")]
    [ProducesResponseType<IReadOnlyList<RoleResponse>>(200)]
    public async Task<IActionResult> List([FromQuery(Name = "")] ListPageRequest page, CancellationToken token)
    {
        var result = await catalog.ListRolesAsync(currentUser.UserId, page, token); Response.SetPage(result); return Ok(result.Items);
    }
}
