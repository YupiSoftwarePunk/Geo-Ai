using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Authorization;
using doc_reader.Infrastructure.Health;

namespace doc_reader.Controllers;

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
    public async Task Live(CancellationToken cancellationToken)
    {
        var report = await _healthCheckService.CheckHealthAsync(registration => registration.Tags.Contains("live"), cancellationToken);
        await HealthCheckResponseWriter.WriteJsonResponse(HttpContext, report);
    }

    // Readiness probes connectivity, not inference quality or model availability.
    [HttpGet("ready")]
    public async Task Ready(CancellationToken cancellationToken)
    {
        var report = await _healthCheckService.CheckHealthAsync(registration => registration.Tags.Contains("ready"), cancellationToken);
        await HealthCheckResponseWriter.WriteJsonResponse(HttpContext, report);
    }
}
