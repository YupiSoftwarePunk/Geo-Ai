using doc_reader.Api.Errors;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.DTO.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace doc_reader.Api.Health;

internal static class HealthCheckResponseWriter
{
    public static async Task WriteJsonResponse(HttpContext context, HealthReport report)
    {
        if (report.Status != HealthStatus.Healthy)
        {
            await ApiErrors.WriteAsync(context, ApiErrors.DependenciesUnavailable,
                healthStatus: report.Status.ToString(), results: report.Entries.ToDictionary(
                    entry => entry.Key, entry => new DependencyHealthResponse(entry.Value.Status.ToString())));
            return;
        }
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.StatusCode = report.Status == HealthStatus.Healthy ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable;
        context.Response.Headers.CacheControl = "no-store";
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        var json = JsonSerializer.Serialize(new HealthResponse(
            report.Status.ToString(), context.TraceIdentifier,
            report.Entries.ToDictionary(entry => entry.Key,
                entry => new DependencyHealthResponse(entry.Value.Status.ToString()))), options);
        await context.Response.WriteAsync(json, context.RequestAborted);
    }
}
