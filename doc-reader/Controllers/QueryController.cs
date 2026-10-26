using doc_reader.Application.DTO.Chats;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController, Authorize, Route("query")]
public sealed class QueryController(QueryService queries, ILogger<QueryController> logger) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<QueryResponse>> Query(QueryRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Prompt))
            return BadRequest(new { error = "The prompt field is required." });
        try
        {
            return Ok(await queries.QueryAsync(request.Prompt, request.UseDocuments, cancellationToken));
        }
        catch (NoReadableDocumentsException exception)
        {
            return BadRequest(new { error = exception.Message, supportedExtensions = queries.SupportedExtensions });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            logger.LogError(exception, "Document query failed while {FailedStep}.", request.UseDocuments
                ? "indexing the documents folder and generating an answer" : "generating an answer with the model");
            return Problem(title: "The document query could not be completed.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }
}
