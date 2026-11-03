using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Documents;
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
using doc_reader.Application.Exceptions;

namespace doc_reader.Api.Controllers;

[ApiController]
[Authorize(Policy = Permissions.ReadAssignedDocuments)]
[Route("api/documents")]
public sealed class DocumentsController(DocumentCatalogService documents, DocumentDownloadService downloads, ICurrentUser currentUser, PaginationOptions pagination) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Получить страницу доступных документов")]
    [ProducesResponseType<IReadOnlyList<DocumentResponse>>(200)]
    public async Task<IActionResult> List([FromQuery(Name = "")] ListPageRequest page, CancellationToken token)
    {
        var result = await documents.ListAsync(currentUser.UserId, page, pagination, token);
        Response.SetPage(result);
        return Ok(result.Items);
    }

    [HttpGet("{documentId}")]
    [EndpointSummary("Получить доступный документ")]
    [ProducesResponseType<DocumentResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> Get([NotEmptyGuid] Guid documentId, CancellationToken token)
    {
        var document = await documents.GetAsync(currentUser.UserId, documentId, token);
        return document is null ? ApiErrors.ToResult(HttpContext, ApiErrors.NotFound) : Ok(document);
    }

    [HttpGet("{documentId}/download")]
    [EndpointSummary("Скачать доступный зарегистрированный документ")]
    [ProducesResponseType<byte[]>(200, "application/octet-stream")]
    [ProducesResponseType<ApiErrorResponse>(413)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(503)]
    public async Task<IActionResult> Download([NotEmptyGuid] Guid documentId, CancellationToken token)
    {
        try
        {
            var file = await downloads.DownloadAsync(currentUser.UserId, documentId, token);
            if (file is null) return ApiErrors.ToResult(HttpContext, ApiErrors.NotFound);
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            return File(file.Content, "application/octet-stream", file.FileName, enableRangeProcessing: false);
        }
        catch (DocumentFileUnavailableException)
        {
            return ApiErrors.ToResult(HttpContext, ApiErrors.ServiceUnavailable);
        }
        catch (DocumentTooLargeException) { return ApiErrors.ToResult(HttpContext, ApiErrors.DocumentTooLarge); }
    }
}
