using doc_reader.Api.Fixtures;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Agents;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[ApiExplorerSettings(GroupName = "fixtures")]
[Authorize(Policy = Permissions.UseAssignedAgents)]
[Route("api/agents")]
public sealed class AgentsController(ApiFixtureResponses fixtures) : ControllerBase
{
    [HttpGet]
    [FixtureEndpoint("Agents_List")]
    [EndpointSummary("Заглушка: Agents List")]
    [ProducesResponseType<IReadOnlyList<AgentResponse>>(200)]
    public IActionResult List([FromQuery(Name = "")] ListPageRequest page) => fixtures.Respond(HttpContext);

    [HttpGet("{agentId}")]
    [FixtureEndpoint("Agents_Get")]
    [EndpointSummary("Заглушка: Agents Get")]
    [ProducesResponseType<AgentResponse>(200)]
    public IActionResult Get([NotEmptyGuid] Guid agentId) => fixtures.Respond(HttpContext);
}
