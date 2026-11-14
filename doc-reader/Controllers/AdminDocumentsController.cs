using doc_reader.Application.Exceptions;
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
using doc_reader.Api.Pagination;
using doc_reader.Api.Errors;
using doc_reader.Application.Options;

namespace doc_reader.Api.Controllers;

[ApiController]
[ApiExplorerSettings(GroupName = "fixtures")]
[Authorize(Policy = Permissions.ManageAssignedKnowledge)]
[Route("api/admin/documents")]
public sealed class AdminDocumentsController(DocumentProcessingService processing, DocumentCatalogService documents, DocumentRegistrationService registration, ICurrentUser currentUser, PaginationOptions pagination, ProcessingJobService jobs) : ControllerBase
{
    [HttpGet]
    [ApiExplorerSettings(GroupName = "v1")]
    [EndpointSummary("Получить страницу административных метаданных документов")]
    [ProducesResponseType<IReadOnlyList<DocumentAdministrationResponse>>(200)]
    public async Task<IActionResult> List([FromQuery(Name = "")] ListPageRequest page, CancellationToken token)
    {
        var result = await documents.ListAdministrationAsync(currentUser.UserId, page, pagination, token);
        Response.SetPage(result);
        return Ok(result.Items);
    }

    [HttpPost]
    [ApiExplorerSettings(GroupName = "v1")]
    [Authorize(Roles = SystemRoles.SystemAdmin)]
    [EndpointSummary("Зарегистрировать выбранный серверный файл и его ACL")]
    [ProducesResponseType<DocumentAdministrationResponse>(201)]
    [ProducesResponseType<ApiErrorResponse>(400)]
    [ProducesResponseType<ApiErrorResponse>(413)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    [ProducesResponseType<ApiErrorResponse>(503)]
    public async Task<IActionResult> Register(RegisterDocumentRequest request, CancellationToken token)
    {
        try
        {
            var result = await registration.RegisterAsync(currentUser.UserId, request, HttpContext.TraceIdentifier, token);
            return CreatedAtAction(nameof(Get), new { documentId = result.Document.Id }, result);
        }
        catch (doc_reader.Application.Exceptions.InvalidDocumentFileReferenceException) { return ApiErrors.ToResult(HttpContext, ApiErrors.InvalidSourceFile); }
        catch (doc_reader.Application.Exceptions.DocumentFileChangedException) { return ApiErrors.ToResult(HttpContext, ApiErrors.SourceFileChanged); }
        catch (doc_reader.Application.Exceptions.DocumentFileUnavailableException) { return ApiErrors.ToResult(HttpContext, ApiErrors.ServiceUnavailable); }
        catch (doc_reader.Application.Exceptions.DocumentExtractionException) { return ApiErrors.ToResult(HttpContext, ApiErrors.DocumentExtractionFailed); }
        catch (doc_reader.Application.Exceptions.DocumentOcrRequiredException) { return ApiErrors.ToResult(HttpContext, ApiErrors.PossibleOcrRequired); }
        catch (doc_reader.Application.Exceptions.NoReadableDocumentsException) { return ApiErrors.ToResult(HttpContext, ApiErrors.NoReadableDocuments); }
        catch (DocumentRegistrationConflictException error) { return ApiErrors.ToResult(HttpContext, error.ContentChanged ? ApiErrors.DocumentVersionChanged : ApiErrors.DocumentAlreadyRegistered); }
        catch (DocumentTooLargeException) { return ApiErrors.ToResult(HttpContext, ApiErrors.DocumentTooLarge); }
        catch (Exception error) when (doc_reader.Infrastructure.Persistence.PersistenceErrors.IsDocumentAlreadyRegistered(error))
        { return ApiErrors.ToResult(HttpContext, ApiErrors.DocumentAlreadyRegistered); }
        catch (Exception error) when (doc_reader.Infrastructure.Persistence.PersistenceErrors.IsReferenceConflict(error))
        { return ApiErrors.ToResult(HttpContext, ApiErrors.DocumentReferenceConflict); }
    }

    [HttpGet("{documentId}")]
    [ApiExplorerSettings(GroupName = "v1")]
    [EndpointSummary("Получить административные метаданные и ACL документа")]
    [ProducesResponseType<DocumentAdministrationResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> Get([NotEmptyGuid] Guid documentId, CancellationToken token)
    {
        var result = await documents.GetAdministrationAsync(currentUser.UserId, documentId, token);
        return result is null ? ApiErrors.ToResult(HttpContext, ApiErrors.NotFound) : Ok(result);
    }

    [HttpGet("{documentId}/status")]
    [ApiExplorerSettings(GroupName = "v1")]
    [EndpointSummary("Получить текущий статус обработки документа")]
    [ProducesResponseType<DocumentProcessingStatusResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(403)]
    public async Task<IActionResult> Status([NotEmptyGuid] Guid documentId, CancellationToken token)
    {
        try { return Ok(await jobs.GetDocumentStatusAsync(currentUser.UserId, documentId, token)); }
        catch (ResourceAccessDeniedException) { return ApiErrors.ToResult(HttpContext, ApiErrors.AccessDenied); }
    }

    [HttpGet("{documentId}/versions")]
    [ApiExplorerSettings(GroupName = "v1")]
    [EndpointSummary("Получить список сохранённых файловых версий документа")]
    [ProducesResponseType<IReadOnlyList<DocumentFileVersionResponse>>(200)]
    [ProducesResponseType<ApiErrorResponse>(403)]
    public async Task<IActionResult> Versions([NotEmptyGuid] Guid documentId, [FromQuery(Name = "")] ListPageRequest page, CancellationToken token)
    {
        try
        {
            var result = await jobs.ListDocumentFileVersionsAsync(currentUser.UserId, documentId, page, pagination, token);
            Response.SetPage(result); return Ok(result.Items);
        }
        catch (ResourceAccessDeniedException) { return ApiErrors.ToResult(HttpContext, ApiErrors.AccessDenied); }
    }

    [HttpPost("{documentId}/retry")]
    [ApiExplorerSettings(GroupName = "v1")]
    [EndpointSummary("Повторить последнее неуспешное задание документа")]
    [ProducesResponseType<ProcessingJobResponse>(202)]
    [ProducesResponseType<ApiErrorResponse>(403)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public async Task<IActionResult> Retry([NotEmptyGuid] Guid documentId, CancellationToken token)
    {
        try
        {
            var job = await jobs.RetryDocumentAsync(currentUser.UserId, documentId, HttpContext.TraceIdentifier, token);
            return AcceptedAtAction(nameof(JobsController.Get), "Jobs", new { jobId = job.Id }, job);
        }
        catch (ResourceAccessDeniedException) { return ApiErrors.ToResult(HttpContext, ApiErrors.AccessDenied); }
        catch (ProcessingJobConflictException) { return ApiErrors.ToResult(HttpContext, ApiErrors.Conflict); }
    }

    [HttpPut("{documentId}/enabled")]
    [ApiExplorerSettings(GroupName = "v1")]
    [EndpointSummary("Включить или отключить документ в пределах назначенных источников")]
    [ProducesResponseType<DocumentAdministrationResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> SetEnabled([NotEmptyGuid] Guid documentId, SetDocumentEnabledRequest request, CancellationToken token)
    {
        try
        {
            await documents.SetEnabledAsync(currentUser.UserId, documentId, request.IsEnabled, HttpContext.TraceIdentifier, token);
            var result = await documents.GetAdministrationAsync(currentUser.UserId, documentId, token);
            return result is null ? ApiErrors.ToResult(HttpContext, ApiErrors.NotFound) : Ok(result);
        }
        catch (doc_reader.Application.Exceptions.ResourceAccessDeniedException) { return ApiErrors.ToResult(HttpContext, ApiErrors.NotFound); }
        catch (ProcessingJobConflictException) { return ApiErrors.ToResult(HttpContext, ApiErrors.Conflict); }
    }

    [HttpPut("{documentId}/access")]
    [ApiExplorerSettings(GroupName = "v1")]
    [Authorize(Roles = SystemRoles.SystemAdmin)]
    [EndpointSummary("Заменить назначения читателей документа")]
    [ProducesResponseType<AccessPolicy>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public async Task<IActionResult> SetAccess([NotEmptyGuid] Guid documentId, SetDocumentAccessRequest request, CancellationToken token) =>
        Ok(await documents.ReplaceAccessAsync(currentUser.UserId, documentId, request.Access.UserIds, request.Access.GroupIds, HttpContext.TraceIdentifier, token, request.ExpectedAccess?.ToState()));

    [HttpPut("{documentId}/sources")]
    [ApiExplorerSettings(GroupName = "v1")]
    [Authorize(Roles = SystemRoles.SystemAdmin)]
    [EndpointSummary("Заменить источники знаний документа")]
    [ProducesResponseType<DocumentAdministrationResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public async Task<IActionResult> SetSources([NotEmptyGuid] Guid documentId, SetDocumentSourcesRequest request, CancellationToken token)
    {
        return Ok(await documents.ReplaceSourcesAsync(currentUser.UserId, documentId, request.KnowledgeSourceIds, HttpContext.TraceIdentifier, token));
    }

    [HttpPut("{documentId}/version-family")]
    [ApiExplorerSettings(GroupName = "v1")]
    [Authorize(Roles = SystemRoles.SystemAdmin)]
    [EndpointSummary("Назначить или удалить явное семейство версий документа")]
    [ProducesResponseType<DocumentAdministrationResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> SetVersionFamily([NotEmptyGuid] Guid documentId, SetDocumentVersionFamilyRequest request, CancellationToken token) =>
        Ok(await documents.SetVersionFamilyAsync(currentUser.UserId, documentId, request.VersionFamilyId, HttpContext.TraceIdentifier, token));

    [HttpPost("{documentId}/refresh")]
    [ApiExplorerSettings(GroupName = "v1")]
    [EndpointSummary("Обновить снимок документа и поставить индексацию в очередь")]
    [ProducesResponseType<ProcessingJobResponse>(202)]
    [ProducesResponseType<ApiErrorResponse>(400)]
    [ProducesResponseType<ApiErrorResponse>(413)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    [ProducesResponseType<ApiErrorResponse>(503)]
    public async Task<IActionResult> Refresh([NotEmptyGuid] Guid documentId, [FromQuery] Guid? knowledgeSourceId, CancellationToken token)
    {
        if (knowledgeSourceId == Guid.Empty) return ApiErrors.ToResult(HttpContext, ApiErrors.InvalidRequest);
        try
        {
            var job = await processing.RefreshAsync(currentUser.UserId, documentId, knowledgeSourceId, HttpContext.TraceIdentifier, token);
            return AcceptedAtAction(nameof(JobsController.Get), "Jobs", new { jobId = job.Id }, job);
        }
        catch (ResourceAccessDeniedException) { return ApiErrors.ToResult(HttpContext, ApiErrors.NotFound); }
        catch (ProcessingJobConflictException) { return ApiErrors.ToResult(HttpContext, ApiErrors.Conflict); }
        catch (DocumentFileChangedException) { return ApiErrors.ToResult(HttpContext, ApiErrors.Conflict); }
        catch (DocumentFileUnavailableException) { return ApiErrors.ToResult(HttpContext, ApiErrors.ServiceUnavailable); }
        catch (DocumentExtractionException) { return ApiErrors.ToResult(HttpContext, ApiErrors.DocumentExtractionFailed); }
        catch (DocumentOcrRequiredException) { return ApiErrors.ToResult(HttpContext, ApiErrors.PossibleOcrRequired); }
        catch (NoReadableDocumentsException) { return ApiErrors.ToResult(HttpContext, ApiErrors.NoReadableDocuments); }
        catch (DocumentTooLargeException) { return ApiErrors.ToResult(HttpContext, ApiErrors.DocumentTooLarge); }
        catch (Exception error) when (error is InferenceOverloadedException or InferenceTimeoutException)
        { return ApiErrors.ToResult(HttpContext, ApiErrors.ForInferenceFailure(error, ApiErrors.ServiceUnavailable)); }
    }

    [HttpDelete("{documentId}/source")]
    [ApiExplorerSettings(GroupName = "v1")]
    [EndpointSummary("Удалить исходный файл документа с сохранением архивных версий")]
    [ProducesResponseType(204)]
    [ProducesResponseType<ApiErrorResponse>(403)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    [ProducesResponseType<ApiErrorResponse>(503)]
    public async Task<IActionResult> DeleteSource([NotEmptyGuid] Guid documentId, CancellationToken token)
    {
        try { await processing.DeleteSourceAsync(currentUser.UserId, documentId, HttpContext.TraceIdentifier, token); return NoContent(); }
        catch (ResourceAccessDeniedException) { return ApiErrors.ToResult(HttpContext, ApiErrors.AccessDenied); }
        catch (ProcessingJobConflictException) { return ApiErrors.ToResult(HttpContext, ApiErrors.Conflict); }
        catch (DocumentFileChangedException) { return ApiErrors.ToResult(HttpContext, ApiErrors.Conflict); }
        catch (DocumentFileUnavailableException) { return ApiErrors.ToResult(HttpContext, ApiErrors.ServiceUnavailable); }
    }

    [HttpDelete("{documentId}/index")]
    [ApiExplorerSettings(GroupName = "v1")]
    [EndpointSummary("Удалить векторы документа, сохранив исходник и назначения")]
    [ProducesResponseType(204)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    [ProducesResponseType<ApiErrorResponse>(503)]
    public async Task<IActionResult> RemoveIndex([NotEmptyGuid] Guid documentId, CancellationToken token)
    {
        try { await processing.RemoveAsync(currentUser.UserId, documentId, HttpContext.TraceIdentifier, token); return NoContent(); }
        catch (ResourceAccessDeniedException) { return ApiErrors.ToResult(HttpContext, ApiErrors.NotFound); }
        catch (ProcessingJobConflictException) { return ApiErrors.ToResult(HttpContext, ApiErrors.Conflict); }
        catch (DocumentFileChangedException) { return ApiErrors.ToResult(HttpContext, ApiErrors.Conflict); }
        catch (DocumentIndexException) { return ApiErrors.ToResult(HttpContext, ApiErrors.ServiceUnavailable); }
        catch (Exception error) when (error is InferenceOverloadedException or InferenceTimeoutException)
        { return ApiErrors.ToResult(HttpContext, ApiErrors.ForInferenceFailure(error, ApiErrors.ServiceUnavailable)); }
    }

    [HttpPost("{documentId}/clear-index")]
    [ApiExplorerSettings(GroupName = "v1")]
    [EndpointSummary("Очистить индекс документа")]
    [ProducesResponseType(204)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    [ProducesResponseType<ApiErrorResponse>(503)]
    public Task<IActionResult> ClearIndex([NotEmptyGuid] Guid documentId, CancellationToken token) => RemoveIndex(documentId, token);
}
