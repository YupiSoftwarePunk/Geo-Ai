using doc_reader.Api.Fixtures;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Jobs;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[ApiExplorerSettings(GroupName = "fixtures")]
[Authorize(Policy = Permissions.ManageAssignedKnowledge)]
[Route("api/jobs")]
public sealed class JobsController(ApiFixtureResponses fixtures) : ControllerBase
{
    [HttpGet]
    [FixtureEndpoint("Jobs_List")]
    [EndpointSummary("Заглушка: Jobs List")]
    [ProducesResponseType<IReadOnlyList<ProcessingJobResponse>>(200)]
    public IActionResult List([FromQuery(Name = "")] ListPageRequest page) => fixtures.Respond(HttpContext);

    [HttpGet("{jobId}")]
    [FixtureEndpoint("Jobs_Get")]
    [EndpointSummary("Заглушка: Jobs Get")]
    [ProducesResponseType<ProcessingJobResponse>(200)]
    public IActionResult Get([NotEmptyGuid] Guid jobId) => fixtures.Respond(HttpContext);
}
