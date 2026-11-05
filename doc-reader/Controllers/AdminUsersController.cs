using doc_reader.Api.Errors;
using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Application.Services;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Accounts;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.DTO.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[Authorize(Policy = Permissions.ManageUsers)]
[Route("api/admin/users")]
public sealed class AdminUsersController(UserRoleService roles, ICurrentUser currentUser) : ControllerBase
{
    [HttpPut("{userId}/role")]
    [EndpointSummary("Изменить роль пользователя и завершить его прежние сессии")]
    [ProducesResponseType<UserResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public async Task<IActionResult> SetRole([NotEmptyGuid] Guid userId, SetUserRoleRequest request, CancellationToken token)
    {
        var result = await roles.ChangeRoleAsync(currentUser.UserId, userId, request.RoleId, HttpContext.TraceIdentifier, token, request.ExpectedRoleId);
        if (result == ChangeUserRoleResult.NotFound) return ApiErrors.ToResult(HttpContext, ApiErrors.UserNotFound);
        if (result == ChangeUserRoleResult.LastAdministrator)
            return ApiErrors.ToResult(HttpContext, new ApiErrors.Definition(409, "last_administrator", "Нельзя изменить роль последнего администратора."));
        var user = await roles.FindUserAsync(currentUser.UserId, userId, token);
        return user is null ? ApiErrors.ToResult(HttpContext, ApiErrors.UserNotFound) : Ok(user);
    }
}
