using doc_reader.Api.Fixtures;
using doc_reader.Application.Contracts;
using doc_reader.Application.Services;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Agents;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[ApiExplorerSettings(GroupName = "fixtures")]
[Authorize(Policy = Permissions.ManageAgents)]
[Route("api/admin/agents")]
public sealed class AdminAgentsController(ApiFixtureResponses fixtures, AgentConfigurationService agents, ICurrentUser currentUser) : ControllerBase
{
    [HttpPut("{agentId}/access")]
    [ApiExplorerSettings(GroupName = "v1")]
    [EndpointSummary("Заменить назначения пользователей и групп агенту")]
    [ProducesResponseType<AccessPolicy>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public async Task<IActionResult> SetAccess([NotEmptyGuid] Guid agentId, SetResourceAccessRequest request, CancellationToken token)
    {
        var version = await agents.ReplaceAccessAsync(currentUser.UserId, agentId, request.Access.UserIds, request.Access.GroupIds, HttpContext.TraceIdentifier, token);
        return Ok(new AccessPolicy(version.UserIds, version.GroupIds));
    }

    [HttpGet]
    [FixtureEndpoint("AdminAgents_List")]
    [EndpointSummary("Заглушка: AdminAgents List")]
    [ProducesResponseType<IReadOnlyList<AgentConfigurationResponse>>(200)]
    public IActionResult List([FromQuery(Name = "")] ListPageRequest page) => fixtures.Respond(HttpContext);

    [HttpPost]
    [FixtureEndpoint("AdminAgents_Create")]
    [EndpointSummary("Заглушка: AdminAgents Create")]
    [ProducesResponseType<AgentConfigurationResponse>(201)]
    public IActionResult Create(SaveAgentRequest request) => fixtures.Respond(HttpContext);

    [HttpGet("{agentId}")]
    [FixtureEndpoint("AdminAgents_Get")]
    [EndpointSummary("Заглушка: AdminAgents Get")]
    [ProducesResponseType<AgentConfigurationResponse>(200)]
    public IActionResult Get([NotEmptyGuid] Guid agentId) => fixtures.Respond(HttpContext);

    [HttpPut("{agentId}")]
    [FixtureEndpoint("AdminAgents_Update")]
    [EndpointSummary("Заглушка: AdminAgents Update")]
    [ProducesResponseType<AgentConfigurationResponse>(200)]
    public IActionResult Update([NotEmptyGuid] Guid agentId, SaveAgentRequest request) => fixtures.Respond(HttpContext);

    [HttpDelete("{agentId}")]
    [FixtureEndpoint("AdminAgents_Delete")]
    [EndpointSummary("Заглушка: AdminAgents Delete")]
    [ProducesResponseType(204)]
    public IActionResult Delete([NotEmptyGuid] Guid agentId) => fixtures.Respond(HttpContext);

    [HttpGet("{agentId}/versions")]
    [FixtureEndpoint("AdminAgents_Versions")]
    [EndpointSummary("Заглушка: AdminAgents Versions")]
    [ProducesResponseType<IReadOnlyList<AgentVersionResponse>>(200)]
    public IActionResult Versions([NotEmptyGuid] Guid agentId, [FromQuery(Name = "")] ListPageRequest page) => fixtures.Respond(HttpContext);

    [HttpGet("{agentId}/versions/{versionId}")]
    [FixtureEndpoint("AdminAgents_GetVersion")]
    [EndpointSummary("Заглушка: AdminAgents GetVersion")]
    [ProducesResponseType<AgentVersionResponse>(200)]
    public IActionResult GetVersion([NotEmptyGuid] Guid agentId, [NotEmptyGuid] Guid versionId) => fixtures.Respond(HttpContext);
}
