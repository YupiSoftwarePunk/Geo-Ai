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
    private readonly ILogger<HealthController> _logger;

    public HealthController(HealthCheckService healthCheckService, ILogger<HealthController> logger)
    {
        _healthCheckService = healthCheckService;
        _logger = logger;
    }

    // Liveness probe – minimal check indicating the app is running
    [HttpGet("live")]
    public async Task Live()
    {
        var report = await _healthCheckService.CheckHealthAsync(registration => registration.Tags.Contains("live"));
        await HealthCheckResponseWriter.WriteJsonResponse(HttpContext, report);
    }

    // Readiness probe – checks dependencies (DB, RAG pipeline)
    [HttpGet("ready")]
    public async Task Ready()
    {
        var report = await _healthCheckService.CheckHealthAsync(registration => registration.Tags.Contains("ready"));
        await HealthCheckResponseWriter.WriteJsonResponse(HttpContext, report);
    }
}
