var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
await using var localServices = await LocalDependencyManager.StartIfEnabledAsync(
    app.Logger,
    app.Lifetime.ApplicationStopping);

var documentRoot = Path.GetFullPath(
    Environment.GetEnvironmentVariable("DOCUMENT_ROOT")
    ?? Path.Combine(AppContext.BaseDirectory, "documents"));
Directory.CreateDirectory(documentRoot);
var rag = new RagPipeline();

app.MapGet("/", () => Results.Ok(new
{
    service = "doc-reader",
    endpoint = "POST /query"
}));

app.MapPost("/query", async (QueryRequest request, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.Prompt))
    {
        return Results.BadRequest(new { error = "The prompt field is required." });
    }

    var documents = await DocumentLoader.LoadAllAsync(documentRoot, cancellationToken);
    if (documents.Count == 0)
    {
        return Results.BadRequest(new
        {
            error = "No readable documents were found in the documents directory.",
            supportedExtensions = DocumentLoader.GetSupportedExtensions()
        });
    }

    var failedStep = "indexing the documents folder and generating an answer";
    try
    {
        var answer = await rag.QueryDocumentsAsync(request.Prompt, documents, cancellationToken);
        return Results.Ok(new QueryResponse(answer, documents.Count, documents.Select(document => document.Source).ToArray()));
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
        throw;
    }
    catch (Exception exception)
    {
        app.Logger.LogError(exception, "Document query failed while {FailedStep}.", failedStep);
        return Results.Problem(
            title: "The document query could not be completed.",
            detail: $"Failed while {failedStep}: {exception.Message}",
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

app.Run();

internal sealed record QueryRequest(string? Prompt);

internal sealed record QueryResponse(string Answer, int DocumentsSearched, IReadOnlyList<string> Sources);
