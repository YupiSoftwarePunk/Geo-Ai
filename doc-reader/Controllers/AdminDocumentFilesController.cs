using doc_reader.Api.Errors;
using doc_reader.Api.Pagination;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Documents;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Services;
using doc_reader.Domain.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[Authorize(Roles = SystemRoles.SystemAdmin)]
[Route("api/admin/document-files")]
public sealed class AdminDocumentFilesController(DocumentFileService files, ICurrentUser actor) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Получить страницу серверных файлов для регистрации")]
    [ProducesResponseType<IReadOnlyList<ServerDocumentFileResponse>>(200)]
    [ProducesResponseType<ApiErrorResponse>(503)]
    public async Task<IActionResult> List([FromQuery(Name = "")] ListPageRequest page, CancellationToken token)
    {
        try
        {
            var result = await files.ListAsync(actor.UserId, page, token);
            Response.SetPage(result);
            return Ok(result.Items);
        }
        catch (DocumentFileUnavailableException) { return ApiErrors.ToResult(HttpContext, ApiErrors.ServiceUnavailable); }
    }
}
