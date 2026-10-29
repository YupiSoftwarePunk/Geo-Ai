using doc_reader.Api.Fixtures;
using doc_reader.Application.Contracts;
using doc_reader.Application.Services;
using doc_reader.Domain.Authorization;
using doc_reader.Application.DTO.Agents;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Documents;
using doc_reader.Application.DTO.Jobs;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[ApiExplorerSettings(GroupName = "fixtures")]
[Authorize(Policy = Permissions.ManageAssignedKnowledge)]
[Route("api/admin/documents")]
public sealed class AdminDocumentsController(ApiFixtureResponses fixtures, DocumentCatalogService documents, ICurrentUser currentUser) : ControllerBase
{
    [HttpGet]
    [FixtureEndpoint("AdminDocuments_List")]
    [EndpointSummary("Заглушка: AdminDocuments List")]
    [ProducesResponseType<IReadOnlyList<DocumentAdministrationResponse>>(200)]
    public IActionResult List([FromQuery(Name = "")] ListPageRequest page) => fixtures.Respond(HttpContext);

    [HttpPost]
    [FixtureEndpoint("AdminDocuments_Register")]
    [EndpointSummary("Заглушка: AdminDocuments Register")]
    [ProducesResponseType<DocumentAdministrationResponse>(201)]
    public IActionResult Register(RegisterDocumentRequest request) => fixtures.Respond(HttpContext);

    [HttpGet("{documentId}")]
    [FixtureEndpoint("AdminDocuments_Get")]
    [EndpointSummary("Заглушка: AdminDocuments Get")]
    [ProducesResponseType<DocumentAdministrationResponse>(200)]
    public IActionResult Get([NotEmptyGuid] Guid documentId) => fixtures.Respond(HttpContext);

    [HttpPut("{documentId}/enabled")]
    [FixtureEndpoint("AdminDocuments_SetEnabled")]
    [EndpointSummary("Заглушка: AdminDocuments SetEnabled")]
    [ProducesResponseType<DocumentAdministrationResponse>(200)]
    public IActionResult SetEnabled([NotEmptyGuid] Guid documentId, SetDocumentEnabledRequest request) => fixtures.Respond(HttpContext);

    [HttpPut("{documentId}/access")]
    [ApiExplorerSettings(GroupName = "v1")]
    [Authorize(Roles = SystemRoles.SystemAdmin)]
    [EndpointSummary("Заменить назначения читателей документа")]
    [ProducesResponseType<AccessPolicy>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public async Task<IActionResult> SetAccess([NotEmptyGuid] Guid documentId, SetDocumentAccessRequest request, CancellationToken token) =>
        Ok(await documents.ReplaceAccessAsync(currentUser.UserId, documentId, request.Access.UserIds, request.Access.GroupIds, HttpContext.TraceIdentifier, token));

    [HttpPut("{documentId}/sources")]
    [FixtureEndpoint("AdminDocuments_SetSources")]
    [EndpointSummary("Заглушка: AdminDocuments SetSources")]
    [ProducesResponseType<DocumentAdministrationResponse>(200)]
    public IActionResult SetSources([NotEmptyGuid] Guid documentId, SetDocumentSourcesRequest request) => fixtures.Respond(HttpContext);

    [HttpPost("{documentId}/refresh")]
    [FixtureEndpoint("AdminDocuments_Refresh")]
    [EndpointSummary("Заглушка: AdminDocuments Refresh")]
    [ProducesResponseType<ProcessingJobResponse>(202)]
    public IActionResult Refresh([NotEmptyGuid] Guid documentId) => fixtures.Respond(HttpContext);

    [HttpDelete("{documentId}/index")]
    [FixtureEndpoint("AdminDocuments_RemoveIndex")]
    [EndpointSummary("Заглушка: AdminDocuments RemoveIndex")]
    [ProducesResponseType(204)]
    public IActionResult RemoveIndex([NotEmptyGuid] Guid documentId) => fixtures.Respond(HttpContext);
}
