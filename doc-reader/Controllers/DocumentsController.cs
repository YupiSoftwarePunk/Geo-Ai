using doc_reader.Api.Fixtures;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Documents;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[ApiExplorerSettings(GroupName = "fixtures")]
[Authorize(Policy = Permissions.ReadAssignedDocuments)]
[Route("api/documents")]
public sealed class DocumentsController(ApiFixtureResponses fixtures) : ControllerBase
{
    [HttpGet]
    [FixtureEndpoint("Documents_List")]
    [EndpointSummary("Заглушка: Documents List")]
    [ProducesResponseType<IReadOnlyList<DocumentResponse>>(200)]
    public IActionResult List([FromQuery(Name = "")] ListPageRequest page) => fixtures.Respond(HttpContext);

    [HttpGet("{documentId}")]
    [FixtureEndpoint("Documents_Get")]
    [EndpointSummary("Заглушка: Documents Get")]
    [ProducesResponseType<DocumentResponse>(200)]
    public IActionResult Get([NotEmptyGuid] Guid documentId) => fixtures.Respond(HttpContext);

    [HttpGet("{documentId}/download")]
    [FixtureEndpoint("Documents_Download", Download = true)]
    [EndpointSummary("Заглушка: Documents Download")]
    [ProducesResponseType<string>(200, "text/plain")]
    public IActionResult Download([NotEmptyGuid] Guid documentId) => fixtures.Respond(HttpContext);
}
