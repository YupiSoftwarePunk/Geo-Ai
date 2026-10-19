var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
await using var localServices = await LocalDependencyManager.StartIfEnabledAsync(
    app.Logger,
    app.Lifetime.ApplicationStopping);

var documentRoot = Path.GetFullPath(
    Environment.GetEnvironmentVariable("DOCUMENT_ROOT")
    ?? Path.Combine(AppContext.BaseDirectory, "documents"));
Directory.CreateDirectory(documentRoot);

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

    if (string.IsNullOrWhiteSpace(request.FilePath))
    {
        return Results.BadRequest(new { error = "The filePath field is required." });
    }

    string resolvedPath;
    try
    {
        resolvedPath = ResolveDocumentPath(request.FilePath, documentRoot);
    }
    catch (ArgumentException)
    {
        return Results.BadRequest(new { error = "The filePath must refer to a file inside the document directory." });
    }

    if (!File.Exists(resolvedPath))
    {
        return Results.NotFound(new { error = "The requested document was not found in the document directory." });
    }

    var documentText = await File.ReadAllTextAsync(resolvedPath, cancellationToken);
    if (string.IsNullOrWhiteSpace(documentText))
    {
        return Results.BadRequest(new { error = "The document contains no text." });
    }

    var failedStep = "initializing the Qdrant collection";
    try
    {
        var rag = new RagPipeline();
        await rag.InitializeCollectionAsync();

        failedStep = "embedding and storing the document";
        await rag.IngestDocumentAsync(documentText);

        failedStep = "searching the document and generating an answer";
        var answer = await rag.QueryAsync(request.Prompt);
        return Results.Ok(new QueryResponse(answer));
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

static string ResolveDocumentPath(string requestedPath, string allowedRoot)
{
    var fullPath = Path.GetFullPath(Path.IsPathRooted(requestedPath)
        ? requestedPath
        : Path.Combine(allowedRoot, requestedPath));

    var comparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;
    var rootPrefix = Path.EndsInDirectorySeparator(allowedRoot)
        ? allowedRoot
        : allowedRoot + Path.DirectorySeparatorChar;

    if (!fullPath.Equals(allowedRoot, comparison) && !fullPath.StartsWith(rootPrefix, comparison))
    {
        throw new ArgumentException("The requested path is outside the document directory.", nameof(requestedPath));
    }

    return fullPath;
}

internal sealed record QueryRequest(string? Prompt, string? FilePath);

internal sealed record QueryResponse(string Answer);
