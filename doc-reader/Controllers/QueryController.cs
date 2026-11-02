using doc_reader.Api.Errors;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController, Authorize(Policy = Permissions.UseOwnChats), Route("query")]
public sealed class QueryController(QueryService queries, ILogger<QueryController> logger) : ControllerBase
{
    [HttpPost]
    [EndpointSummary("Получить полный ответ модели без сохранения диалога")]
    [ProducesResponseType<QueryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<QueryResponse>> Query(QueryRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await queries.QueryAsync(request.Prompt!, request.UseDocuments, cancellationToken));
        }
        catch (ResourceAccessDeniedException)
        {
            return ApiErrors.ToResult(HttpContext, ApiErrors.AccessDenied);
        }
        catch (NoReadableDocumentsException)
        {
            return ApiErrors.ToResult(HttpContext, ApiErrors.NoReadableDocuments, supportedExtensions: queries.SupportedExtensions);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            logger.LogError("Document query failed with {ExceptionType} while {FailedStep}.", exception.GetType().Name, request.UseDocuments
                ? "indexing the documents folder and generating an answer" : "generating an answer with the model");
            return ApiErrors.ToResult(HttpContext, ApiErrors.ForInferenceFailure(exception, ApiErrors.QueryFailed));
        }
    }
}
