using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Authorization;
using doc_reader.Api.Health;
using doc_reader.Application.DTO.Diagnostics;
using doc_reader.Application.DTO.Errors;
using doc_reader.Api.Errors;
using doc_reader.Infrastructure.Health;

namespace doc_reader.Api.Controllers;

[ApiController]
[Route("health")]
[AllowAnonymous]
public class HealthController : ControllerBase
{
    private readonly HealthCheckService _healthCheckService;
    private readonly HealthProbeOptions _probes;

    public HealthController(HealthCheckService healthCheckService, HealthProbeOptions probes)
    {
        _healthCheckService = healthCheckService;
        _probes = probes;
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
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_probes.Timeout);
        var check = _healthCheckService.CheckHealthAsync(registration => registration.Tags.Contains("ready"), deadline.Token);
        try
        {
            var report = await check.WaitAsync(_probes.Timeout, cancellationToken);
            await HealthCheckResponseWriter.WriteJsonResponse(HttpContext, report);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
            (error is TimeoutException || error is OperationCanceledException && deadline.IsCancellationRequested))
        {
            deadline.Cancel();
            _ = check.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            await ApiErrors.WriteAsync(HttpContext, ApiErrors.DependenciesUnavailable, healthStatus: "Unhealthy");
        }
    }
}
