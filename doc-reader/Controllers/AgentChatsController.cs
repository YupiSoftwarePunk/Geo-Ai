using doc_reader.Api.Fixtures;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[ApiExplorerSettings(GroupName = "fixtures")]
[Authorize(Policy = Permissions.UseOwnChats)]
[Route("api/agent-chats")]
public sealed class AgentChatsController(ApiFixtureResponses fixtures) : ControllerBase
{
    [HttpGet]
    [FixtureEndpoint("AgentChats_List")]
    [EndpointSummary("Заглушка: AgentChats List")]
    [ProducesResponseType<IReadOnlyList<AgentChatResponse>>(200)]
    public IActionResult List([FromQuery(Name = "")] ListPageRequest page) => fixtures.Respond(HttpContext);

    [HttpPost]
    [FixtureEndpoint("AgentChats_Create")]
    [EndpointSummary("Заглушка: AgentChats Create")]
    [ProducesResponseType<AgentChatResponse>(201)]
    public IActionResult Create(CreateAgentChatRequest request) => fixtures.Respond(HttpContext);

    [HttpGet("{chatId}")]
    [FixtureEndpoint("AgentChats_Get")]
    [EndpointSummary("Заглушка: AgentChats Get")]
    [ProducesResponseType<AgentChatResponse>(200)]
    public IActionResult Get([NotEmptyGuid] Guid chatId) => fixtures.Respond(HttpContext);

    [HttpPatch("{chatId}")]
    [FixtureEndpoint("AgentChats_Rename")]
    [EndpointSummary("Заглушка: AgentChats Rename")]
    [ProducesResponseType<AgentChatResponse>(200)]
    public IActionResult Rename([NotEmptyGuid] Guid chatId, RenameChatRequest request) => fixtures.Respond(HttpContext);

    [HttpDelete("{chatId}")]
    [FixtureEndpoint("AgentChats_Delete")]
    [EndpointSummary("Заглушка: AgentChats Delete")]
    [ProducesResponseType(204)]
    public IActionResult Delete([NotEmptyGuid] Guid chatId) => fixtures.Respond(HttpContext);

    [HttpGet("{chatId}/export")]
    [FixtureEndpoint("AgentChats_Export", Download = true)]
    [EndpointSummary("Заглушка: AgentChats Export")]
    [ProducesResponseType<string>(200, "text/plain")]
    public IActionResult Export([NotEmptyGuid] Guid chatId) => fixtures.Respond(HttpContext);
}
