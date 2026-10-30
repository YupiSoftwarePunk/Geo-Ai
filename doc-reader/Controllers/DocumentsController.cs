using doc_reader.Api.Fixtures;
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

namespace doc_reader.Api.Controllers;

[ApiController]
[Authorize(Policy = Permissions.ReadAssignedDocuments)]
[Route("api/documents")]
public sealed class DocumentsController(ApiFixtureResponses fixtures, DocumentCatalogService documents, ICurrentUser currentUser, PaginationOptions pagination) : ControllerBase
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
    [ApiExplorerSettings(GroupName = "fixtures")]
    [FixtureEndpoint("Documents_Download", Download = true)]
    [EndpointSummary("Заглушка: Documents Download")]
    [ProducesResponseType<string>(200, "text/plain")]
    public IActionResult Download([NotEmptyGuid] Guid documentId) => fixtures.Respond(HttpContext);
}
