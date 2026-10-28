using doc_reader.Api.Fixtures;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Jobs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[ApiExplorerSettings(GroupName = "fixtures")]
[Authorize(Policy = Permissions.ManageAssignedKnowledge)]
[Route("api/admin/jobs")]
public sealed class AdminJobsController(ApiFixtureResponses fixtures) : ControllerBase
{
    [HttpPost("retry")]
    [FixtureEndpoint("AdminJobs_Retry")]
    [EndpointSummary("Заглушка: AdminJobs Retry")]
    [ProducesResponseType<ProcessingJobResponse>(202)]
    public IActionResult Retry(RetryProcessingJobRequest request) => fixtures.Respond(HttpContext);

    [HttpPost]
    [FixtureEndpoint("AdminJobs_Create")]
    [EndpointSummary("Заглушка: AdminJobs Create")]
    [ProducesResponseType<ProcessingJobResponse>(202)]
    public IActionResult Create(CreateProcessingJobRequest request) => fixtures.Respond(HttpContext);
}
