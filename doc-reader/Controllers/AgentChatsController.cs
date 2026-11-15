using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using doc_reader.Application.Services;
using doc_reader.Application.DTO.Errors;
using doc_reader.Api.Errors;
using doc_reader.Api.Pagination;
using doc_reader.Api.Serialization;

namespace doc_reader.Api.Controllers;

[ApiController]
[Authorize(Policy = Permissions.UseOwnChats)]
[Route("api/agent-chats")]
public sealed class AgentChatsController(AgentChatService chats, AgentChatExportWriter exportWriter) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Получить страницу своих доступных агентских диалогов")]
    [ProducesResponseType<IReadOnlyList<AgentChatResponse>>(200)]
    public async Task<IActionResult> List([FromQuery(Name = "")] ListPageRequest page, CancellationToken token)
    {
        var result = await chats.ListAsync(page, token);
        Response.SetPage(result);
        return Ok(result.Items);
    }

    [HttpPost]
    [Authorize(Policy = Permissions.UseAssignedAgents)]
    [EndpointSummary("Создать свой диалог с доступным активным агентом")]
    [ProducesResponseType<AgentChatResponse>(201)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> Create(CreateAgentChatRequest request, CancellationToken token)
    {
        var chat = await chats.CreateAsync(request, token);
        return chat is null ? ApiErrors.ToResult(HttpContext, ApiErrors.NotFound) : CreatedAtAction(nameof(Get), new { chatId = chat.Id }, chat);
    }

    [HttpGet("{chatId}")]
    [EndpointSummary("Получить свой доступный диалог с агентом")]
    [ProducesResponseType<AgentChatResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> Get([NotEmptyGuid] Guid chatId, CancellationToken token)
    {
        var chat = await chats.GetAsync(chatId, token);
        return chat is null ? ApiErrors.ToResult(HttpContext, ApiErrors.NotFound) : Ok(chat);
    }

    [HttpPatch("{chatId}")]
    [EndpointSummary("Переименовать свой доступный диалог с агентом")]
    [ProducesResponseType<AgentChatResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> Rename([NotEmptyGuid] Guid chatId, RenameChatRequest request, CancellationToken token)
    {
        var chat = await chats.RenameAsync(chatId, request.Title, token);
        return chat is null ? ApiErrors.ToResult(HttpContext, ApiErrors.NotFound) : Ok(chat);
    }

    [HttpDelete("{chatId}")]
    [EndpointSummary("Удалить свой доступный диалог с агентом")]
    [ProducesResponseType(204)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> Delete([NotEmptyGuid] Guid chatId, CancellationToken token) =>
        await chats.DeleteAsync(chatId, token) ? NoContent() : ApiErrors.ToResult(HttpContext, ApiErrors.NotFound);

    [HttpGet("{chatId}/export")]
    [EndpointSummary("Экспортировать свою разрешённую историю диалога с агентом")]
    [ProducesResponseType<string>(200, "text/plain")]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(413)]
    [ProducesResponseType<ApiErrorResponse>(503)]
    public async Task<IActionResult> Export([NotEmptyGuid] Guid chatId, CancellationToken token)
    {
        var export = await chats.ExportAsync(chatId, token);
        if (export is null) return ApiErrors.ToResult(HttpContext, ApiErrors.NotFound);
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(exportWriter.Write(HttpContext, export), "text/plain; charset=utf-8", $"chat-{chatId}.txt");
    }
}
