using doc_reader.Api.Pagination;
using doc_reader.Application.Authorization;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Validation;
using doc_reader.Application.Models;
using doc_reader.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController, Authorize(Policy = Permissions.ManageUsers), Route("api/admin/departments")]
public sealed class AdminDepartmentsController(DepartmentService departments, ICurrentUser currentUser) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Получить страницу подразделений")]
    [ProducesResponseType<IReadOnlyList<DepartmentResponse>>(200)]
    public async Task<IActionResult> List([FromQuery(Name = "")] ListPageRequest page, CancellationToken token)
    {
        var result = await departments.ListAsync(currentUser.UserId, page, token);
        Response.SetPage(result);
        return Ok(result.Items);
    }

    [HttpPost]
    [EndpointSummary("Создать подразделение")]
    [ProducesResponseType<DepartmentResponse>(201)]
    public async Task<IActionResult> Create(CreateDepartmentRequest request, CancellationToken token) =>
        StatusCode(201, await departments.CreateAsync(currentUser.UserId, request.Name, HttpContext.TraceIdentifier, token));

    [HttpPut("/api/admin/users/{userId}/departments")]
    [EndpointSummary("Назначить пользователю подразделения независимо от групп ACL")]
    [ProducesResponseType<UserDepartmentsResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public async Task<IActionResult> SetUser([NotEmptyGuid] Guid userId, SetUserDepartmentsRequest request, CancellationToken token) =>
        Ok(await departments.ReplaceUserAsync(currentUser.UserId, userId, request.DepartmentIds, HttpContext.TraceIdentifier, token));

    [HttpGet("/api/admin/users/{userId}/departments")]
    [EndpointSummary("Получить назначенные пользователю подразделения")]
    [ProducesResponseType<UserDepartmentsResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> GetUser([NotEmptyGuid] Guid userId, CancellationToken token) =>
        Ok(await departments.GetUserAsync(currentUser.UserId, userId, token));

    [HttpGet("/api/admin/agents/{agentId}/departments")]
    [EndpointSummary("Получить область подразделений агента")]
    [ProducesResponseType<DepartmentScopeResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> GetAgent([NotEmptyGuid] Guid agentId, CancellationToken token) =>
        Ok(await departments.GetScopeAsync(currentUser.UserId, DepartmentResource.Agent, agentId, token));

    [HttpGet("/api/admin/knowledge-sources/{sourceId}/departments")]
    [EndpointSummary("Получить область подразделений источника")]
    [ProducesResponseType<DepartmentScopeResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> GetSource([NotEmptyGuid] Guid sourceId, CancellationToken token) =>
        Ok(await departments.GetScopeAsync(currentUser.UserId, DepartmentResource.KnowledgeSource, sourceId, token));

    [HttpGet("/api/admin/documents/{documentId}/departments")]
    [EndpointSummary("Получить область подразделений документа")]
    [ProducesResponseType<DepartmentScopeResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> GetDocument([NotEmptyGuid] Guid documentId, CancellationToken token) =>
        Ok(await departments.GetScopeAsync(currentUser.UserId, DepartmentResource.Document, documentId, token));

    [HttpPut("/api/admin/agents/{agentId}/departments")]
    [EndpointSummary("Задать подразделения агента или явно сделать его общим")]
    [ProducesResponseType<DepartmentScopeResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public Task<IActionResult> SetAgent([NotEmptyGuid] Guid agentId, SetDepartmentScopeRequest request, CancellationToken token) =>
        SetScope(DepartmentResource.Agent, agentId, request, token);

    [HttpPut("/api/admin/knowledge-sources/{sourceId}/departments")]
    [EndpointSummary("Задать подразделения источника или явно сделать его общим")]
    [ProducesResponseType<DepartmentScopeResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public Task<IActionResult> SetSource([NotEmptyGuid] Guid sourceId, SetDepartmentScopeRequest request, CancellationToken token) =>
        SetScope(DepartmentResource.KnowledgeSource, sourceId, request, token);

    [HttpPut("/api/admin/documents/{documentId}/departments")]
    [EndpointSummary("Задать подразделения документа или явно сделать его общим")]
    [ProducesResponseType<DepartmentScopeResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public Task<IActionResult> SetDocument([NotEmptyGuid] Guid documentId, SetDepartmentScopeRequest request, CancellationToken token) =>
        SetScope(DepartmentResource.Document, documentId, request, token);

    private async Task<IActionResult> SetScope(DepartmentResource resource, Guid id, SetDepartmentScopeRequest request, CancellationToken token) =>
        Ok(await departments.ReplaceScopeAsync(currentUser.UserId, resource, id, request.IsSharedAcrossDepartments, request.DepartmentIds, HttpContext.TraceIdentifier, token));
}
