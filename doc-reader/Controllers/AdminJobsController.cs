using doc_reader.Api.Errors;
using doc_reader.Application.Contracts;
using doc_reader.Application.Services;
using doc_reader.Application.Exceptions;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Jobs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[Authorize(Policy = Permissions.ManageAssignedKnowledge)]
[Route("api/admin/jobs")]
public sealed class AdminJobsController(ProcessingJobService jobs, ICurrentUser currentUser) : ControllerBase
{
    [HttpPost("retry")]
    [EndpointSummary("Поставить новую попытку последнего неуспешного задания")]
    [ProducesResponseType<ProcessingJobResponse>(202)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public Task<IActionResult> Retry(RetryProcessingJobRequest request, CancellationToken token) =>
        Enqueue(() => jobs.RetryAsync(currentUser.UserId, request.JobId, HttpContext.TraceIdentifier, token));

    [HttpPost]
    [EndpointSummary("Поставить подготовленный документ в очередь индексации")]
    [ProducesResponseType<ProcessingJobResponse>(202)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public Task<IActionResult> Create(CreateProcessingJobRequest request, CancellationToken token) =>
        Enqueue(() => jobs.CreateAsync(currentUser.UserId, request, HttpContext.TraceIdentifier, token));

    private async Task<IActionResult> Enqueue(Func<Task<ProcessingJobResponse>> command)
    {
        try
        {
            var job = await command();
            return AcceptedAtAction(nameof(JobsController.Get), "Jobs", new { jobId = job.Id }, job);
        }
        catch (ResourceAccessDeniedException) { return ApiErrors.ToResult(HttpContext, ApiErrors.NotFound); }
        catch (ProcessingJobConflictException) { return ApiErrors.ToResult(HttpContext, ApiErrors.Conflict); }
    }
}
