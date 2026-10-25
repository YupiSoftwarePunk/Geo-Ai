using doc_reader.Contracts;
using doc_reader.Services;

namespace doc_reader.Endpoints;

public static class QueryEndpoints
{
    public static void MapQueryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/", () => Results.Ok(new
        {
            service = "doc-reader",
            endpoints = new[] { "POST /query", "GET /api/chats", "POST /api/chats" }
        })).AllowAnonymous();
        endpoints.MapPost("/query", QueryAsync).RequireAuthorization();
    }

    private static async Task<IResult> QueryAsync(QueryRequest request, QueryService queries, ILogger<QueryService> logger, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Prompt))
            return Results.BadRequest(new { error = "The prompt field is required." });
        try
        {
            return Results.Ok(await queries.QueryAsync(request.Prompt, request.UseDocuments, cancellationToken));
        }
        catch (NoReadableDocumentsException exception)
        {
            return Results.BadRequest(new { error = exception.Message, supportedExtensions = queries.SupportedExtensions });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            logger.LogError(exception, "Document query failed while {FailedStep}.", request.UseDocuments
                ? "indexing the documents folder and generating an answer" : "generating an answer with the model");
            return Results.Problem(title: "The document query could not be completed.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }
}
