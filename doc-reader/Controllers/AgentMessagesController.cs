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
[Route("api/agent-chats/{chatId}/messages")]
public sealed class AgentMessagesController(ApiFixtureResponses fixtures) : ControllerBase
{
    [HttpGet]
    [FixtureEndpoint("AgentMessages_List")]
    [EndpointSummary("Заглушка: AgentMessages List")]
    [ProducesResponseType<IReadOnlyList<ChatMessageResponse>>(200)]
    public IActionResult List([NotEmptyGuid] Guid chatId, [FromQuery(Name = "")] MessagePageRequest page) => fixtures.Respond(HttpContext);

    [HttpPost]
    [FixtureEndpoint("AgentMessages_Send")]
    [EndpointSummary("Заглушка: AgentMessages Send")]
    [ProducesResponseType<ChatMessageResponse>(200)]
    public IActionResult Send([NotEmptyGuid] Guid chatId, SendChatMessageRequest request) => fixtures.Respond(HttpContext);
}
