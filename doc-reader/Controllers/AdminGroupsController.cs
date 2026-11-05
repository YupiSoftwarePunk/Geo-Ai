using doc_reader.Api.Pagination;
using doc_reader.Application.Exceptions;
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
using System.ComponentModel.DataAnnotations;

namespace doc_reader.Api.Controllers;

[ApiController]
[Authorize(Policy = Permissions.ManageUsers)]
[Route("api/admin/groups")]
public sealed class AdminGroupsController(IdentityCatalogService catalog, GroupMembershipService membership, ICurrentUser currentUser) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Получить страницу групп с поиском по имени")]
    [ProducesResponseType<IReadOnlyList<GroupResponse>>(200)]
    public async Task<IActionResult> List([FromQuery(Name = "")] ListPageRequest page,
        [FromQuery, RegularExpression(@"\A[^\x00]*\z", ErrorMessage = "Недопустимый символ в строке поиска.")] string? search, CancellationToken token)
    {
        var result = await catalog.ListGroupsAsync(currentUser.UserId, page, token, search); Response.SetPage(result); return Ok(result.Items);
    }

    [HttpPost]
    [EndpointSummary("Создать пустую группу")]
    [ProducesResponseType<GroupResponse>(201)]
    public async Task<IActionResult> Create(SaveGroupRequest request, CancellationToken token)
    {
        var group = await catalog.SaveGroupAsync(currentUser.UserId, null, request.Name, HttpContext.TraceIdentifier, token);
        return CreatedAtAction(nameof(Get), new { groupId = group.Id }, group);
    }

    [HttpGet("{groupId}")]
    [EndpointSummary("Получить группу и текущий состав")]
    [ProducesResponseType<GroupResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> Get([NotEmptyGuid] Guid groupId, CancellationToken token)
    {
        var group = await catalog.FindGroupAsync(currentUser.UserId, groupId, token);
        return group is null ? ApiErrors.ToResult(HttpContext, ApiErrors.NotFound) : Ok(group);
    }

    [HttpPut("{groupId}")]
    [EndpointSummary("Изменить имя группы без изменения членства")]
    [ProducesResponseType<GroupResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> Update([NotEmptyGuid] Guid groupId, SaveGroupRequest request, CancellationToken token)
    {
        try { return Ok(await catalog.SaveGroupAsync(currentUser.UserId, groupId, request.Name, HttpContext.TraceIdentifier, token)); }
        catch (KeyNotFoundException) { return ApiErrors.ToResult(HttpContext, ApiErrors.NotFound); }
    }

    [HttpDelete("{groupId}")]
    [EndpointSummary("Удалить группу без ресурсных назначений")]
    [ProducesResponseType(204)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public async Task<IActionResult> Delete([NotEmptyGuid] Guid groupId, CancellationToken token)
    {
        try { await catalog.DeleteGroupAsync(currentUser.UserId, groupId, HttpContext.TraceIdentifier, token); return NoContent(); }
        catch (KeyNotFoundException) { return ApiErrors.ToResult(HttpContext, ApiErrors.NotFound); }
        catch (GroupInUseException) { return ApiErrors.ToResult(HttpContext, ApiErrors.Conflict); }
    }

    [HttpPut("{groupId}/members")]
    [ApiExplorerSettings(GroupName = "v1")]
    [EndpointSummary("Заменить состав существующей группы")]
    [ProducesResponseType<ApiErrorResponse>(409)]
    [ProducesResponseType<GroupResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> SetMembers([NotEmptyGuid] Guid groupId, SetGroupMembersRequest request, CancellationToken token)
    {
        try { await membership.ReplaceMembersAsync(currentUser.UserId, groupId, request.UserIds, HttpContext.TraceIdentifier, token, request.ExpectedUserIds); }
        catch (KeyNotFoundException) { return ApiErrors.ToResult(HttpContext, ApiErrors.NotFound); }
        var group = await membership.FindGroupAsync(currentUser.UserId, groupId, token);
        return group is null ? ApiErrors.ToResult(HttpContext, ApiErrors.NotFound) : Ok(group);
    }
}
