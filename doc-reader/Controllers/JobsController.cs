using doc_reader.Api.Errors;
using doc_reader.Api.Pagination;
using doc_reader.Application.Contracts;
using doc_reader.Application.Services;
using doc_reader.Application.Options;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Jobs;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[Authorize(Policy = Permissions.ManageAssignedKnowledge)]
[Route("api/jobs")]
public sealed class JobsController(ProcessingJobService jobs, ICurrentUser currentUser, PaginationOptions pagination) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Получить страницу заданий назначенных источников")]
    [ProducesResponseType<IReadOnlyList<ProcessingJobResponse>>(200)]
    public async Task<IActionResult> List([FromQuery(Name = "")] ListPageRequest page, CancellationToken token)
    {
        var result = await jobs.ListAsync(currentUser.UserId, page, pagination, token);
        Response.SetPage(result);
        return Ok(result.Items);
    }

    [HttpGet("{jobId}")]
    [EndpointSummary("Получить задание с проверкой текущего назначения источника")]
    [ProducesResponseType<ProcessingJobResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> Get([NotEmptyGuid] Guid jobId, CancellationToken token)
    {
        var job = await jobs.GetAsync(currentUser.UserId, jobId, token);
        return job is null ? ApiErrors.ToResult(HttpContext, ApiErrors.NotFound) : Ok(job);
    }
}
