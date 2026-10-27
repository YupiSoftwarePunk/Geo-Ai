using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Authorization;
using doc_reader.Api.Health;
using doc_reader.Application.DTO.Diagnostics;
using doc_reader.Application.DTO.Errors;

namespace doc_reader.Api.Controllers;

[ApiController]
[Route("health")]
[AllowAnonymous]
public class HealthController : ControllerBase
{
    private readonly HealthCheckService _healthCheckService;

    public HealthController(HealthCheckService healthCheckService)
    {
        _healthCheckService = healthCheckService;
    }

    // Liveness probe – minimal check indicating the app is running
    [HttpGet("live")]
    [EndpointSummary("Проверка работы HTTP-сервера")]
    [ProducesResponseType<HealthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)]
    public async Task Live(CancellationToken cancellationToken)
    {
        var report = await _healthCheckService.CheckHealthAsync(registration => registration.Tags.Contains("live"), cancellationToken);
        await HealthCheckResponseWriter.WriteJsonResponse(HttpContext, report);
    }

    // Readiness probes connectivity, not inference quality or model availability.
    [HttpGet("ready")]
    [EndpointSummary("Проверка доступности зависимостей")]
    [ProducesResponseType<HealthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)]
    public async Task Ready(CancellationToken cancellationToken)
    {
        var report = await _healthCheckService.CheckHealthAsync(registration => registration.Tags.Contains("ready"), cancellationToken);
        await HealthCheckResponseWriter.WriteJsonResponse(HttpContext, report);
    }
}
