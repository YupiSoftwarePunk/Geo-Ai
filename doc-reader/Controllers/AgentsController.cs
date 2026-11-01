using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Agents;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using doc_reader.Application.Contracts;
using doc_reader.Application.Services;
using doc_reader.Application.Options;
using doc_reader.Application.DTO.Errors;
using doc_reader.Api.Errors;
using doc_reader.Api.Pagination;

namespace doc_reader.Api.Controllers;

[ApiController]
[Authorize(Policy = Permissions.UseAssignedAgents)]
[Route("api/agents")]
public sealed class AgentsController(AgentConfigurationService agents, ICurrentUser currentUser, PaginationOptions pagination) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Получить страницу доступных активных агентов")]
    [ProducesResponseType<IReadOnlyList<AgentResponse>>(200)]
    public async Task<IActionResult> List([FromQuery(Name = "")] ListPageRequest page, CancellationToken token)
    {
        var result = await agents.ListAvailableAsync(currentUser.UserId, page, pagination, token);
        Response.SetPage(result);
        return Ok(result.Items);
    }

    [HttpGet("{agentId}")]
    [EndpointSummary("Получить доступного активного агента")]
    [ProducesResponseType<AgentResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> Get([NotEmptyGuid] Guid agentId, CancellationToken token)
    {
        var agent = await agents.GetAvailableAsync(currentUser.UserId, agentId, token);
        return agent is null ? ApiErrors.ToResult(HttpContext, ApiErrors.NotFound) : Ok(agent);
    }
}
