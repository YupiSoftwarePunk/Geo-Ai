using doc_reader.Api.Fixtures;
using doc_reader.Application.Authorization;
using doc_reader.Domain.Authorization;
using doc_reader.Application.DTO.KnowledgeSources;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController]
[ApiExplorerSettings(GroupName = "fixtures")]
[Authorize(Policy = Permissions.ManageAssignedKnowledge)]
[Route("api/admin/knowledge-sources")]
public sealed class AdminKnowledgeSourcesController(ApiFixtureResponses fixtures) : ControllerBase
{
    [HttpGet]
    [FixtureEndpoint("AdminKnowledgeSources_List")]
    [EndpointSummary("Заглушка: AdminKnowledgeSources List")]
    [ProducesResponseType<IReadOnlyList<KnowledgeSourceResponse>>(200)]
    public IActionResult List([FromQuery(Name = "")] ListPageRequest page) => fixtures.Respond(HttpContext);

    [HttpPost]
    [FixtureEndpoint("AdminKnowledgeSources_Create")]
    [EndpointSummary("Заглушка: AdminKnowledgeSources Create")]
    [Authorize(Roles = SystemRoles.SystemAdmin)]
    [ProducesResponseType<KnowledgeSourceResponse>(201)]
    public IActionResult Create(SaveKnowledgeSourceRequest request) => fixtures.Respond(HttpContext);

    [HttpGet("{sourceId}")]
    [FixtureEndpoint("AdminKnowledgeSources_Get")]
    [EndpointSummary("Заглушка: AdminKnowledgeSources Get")]
    [ProducesResponseType<KnowledgeSourceResponse>(200)]
    public IActionResult Get([NotEmptyGuid] Guid sourceId) => fixtures.Respond(HttpContext);

    [HttpPut("{sourceId}")]
    [FixtureEndpoint("AdminKnowledgeSources_Update")]
    [EndpointSummary("Заглушка: AdminKnowledgeSources Update")]
    [ProducesResponseType<KnowledgeSourceResponse>(200)]
    public IActionResult Update([NotEmptyGuid] Guid sourceId, SaveKnowledgeSourceRequest request) => fixtures.Respond(HttpContext);

    [HttpDelete("{sourceId}")]
    [FixtureEndpoint("AdminKnowledgeSources_Delete")]
    [EndpointSummary("Заглушка: AdminKnowledgeSources Delete")]
    [Authorize(Roles = SystemRoles.SystemAdmin)]
    [ProducesResponseType(204)]
    public IActionResult Delete([NotEmptyGuid] Guid sourceId) => fixtures.Respond(HttpContext);
}
