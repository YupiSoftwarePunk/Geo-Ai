using doc_reader.Application.Services;
using doc_reader.Application.Contracts;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Administration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[Authorize(Policy = Permissions.ManageSettings)]
[Route("api/admin/settings")]
public sealed class AdminSettingsController(SystemAdministrationService service, ICurrentUser user) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Получить переопределения настроек")]
    [ProducesResponseType<SystemSettingsResponse>(200)]
    public async Task<IActionResult> Get(CancellationToken token) => Ok(await service.GetAsync(user.UserId, token));

    [HttpPut]
    [EndpointSummary("Заменить настройки для последующих операций")]
    [ProducesResponseType<SystemSettingsResponse>(200)]
    public async Task<IActionResult> Update(SaveSystemSettingsRequest request, CancellationToken token) => Ok(await service.SaveAsync(user.UserId, request, HttpContext.TraceIdentifier, token));
}
