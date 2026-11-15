using doc_reader.Api.Errors;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.DTO.Validation;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[Authorize(Policy = Permissions.UseAssignedAgents)]
[Route("api/agent-chats/{chatId}/geological-drafts")]
public sealed class GeologicalDraftsController(GeologicalDraftGenerationService drafts) : ControllerBase
{
    [HttpPost]
    [EndpointSummary("Создать черновик геологического документа по доступным источникам")]
    [ProducesResponseType<GeologicalDraft>(200)]
    [ProducesResponseType<ApiErrorResponse>(400)]
    [ProducesResponseType<ApiErrorResponse>(403)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(503)]
    public async Task<IActionResult> Create([NotEmptyGuid] Guid chatId, GeologicalDraftRequest request, CancellationToken token)
    {
        try
        {
            var draft = await drafts.GenerateAsync(chatId, request, token);
            return draft is null ? ApiErrors.ToResult(HttpContext, ApiErrors.NotFound) : Ok(draft);
        }
        catch (ResourceAccessDeniedException) { return ApiErrors.ToResult(HttpContext, ApiErrors.AccessDenied); }
        catch (ArgumentException) { return ApiErrors.ToResult(HttpContext, ApiErrors.ValidationFailed); }
    }
}
