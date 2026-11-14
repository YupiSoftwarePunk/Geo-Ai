using doc_reader.Application.Services;
using doc_reader.Application.Contracts;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Administration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using doc_reader.Api.Errors;
using doc_reader.Application.DTO.Errors;

namespace doc_reader.Api.Controllers;

[ApiController]
[Authorize(Policy = Permissions.ManageSettings)]
[Route("api/admin/status")]
public sealed class AdminStatusController(SystemAdministrationService service, ICurrentUser user) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Проверить зависимости и получить счётчики очереди")]
    [ProducesResponseType<SystemStatusResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(503)]
    public async Task<IActionResult> Get(CancellationToken token)
    {
        try { return Ok(await service.StatusAsync(user.UserId, token)); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return ApiErrors.ToResult(HttpContext, ApiErrors.ServiceUnavailable); }
    }
}
