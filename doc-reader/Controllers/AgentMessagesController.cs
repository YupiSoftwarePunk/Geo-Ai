using doc_reader.Api.Fixtures;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using doc_reader.Application.Services;
using doc_reader.Api.Pagination;
using doc_reader.Api.Errors;
using doc_reader.Application.DTO.Errors;

namespace doc_reader.Api.Controllers;

[ApiController]
[ApiExplorerSettings(GroupName = "fixtures")]
[Authorize(Policy = Permissions.UseOwnChats)]
[Route("api/agent-chats/{chatId}/messages")]
public sealed class AgentMessagesController(ApiFixtureResponses fixtures, AgentChatService chats) : ControllerBase
{
    [HttpGet]
    [ApiExplorerSettings(GroupName = "v1")]
    [EndpointSummary("Получить страницу разрешённой истории своего диалога с агентом")]
    [ProducesResponseType<IReadOnlyList<ChatMessageResponse>>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> List([NotEmptyGuid] Guid chatId, [FromQuery(Name = "")] MessagePageRequest page, CancellationToken token)
    {
        var messages = await chats.GetMessagesAsync(chatId, page, token);
        if (messages is null) return ApiErrors.ToResult(HttpContext, ApiErrors.NotFound);
        Response.SetPage(messages);
        return Ok(messages.Items);
    }

    [HttpPost]
    [FixtureEndpoint("AgentMessages_Send")]
    [EndpointSummary("Заглушка: AgentMessages Send")]
    [ProducesResponseType<ChatMessageResponse>(200)]
    public IActionResult Send([NotEmptyGuid] Guid chatId, SendChatMessageRequest request) => fixtures.Respond(HttpContext);
}
