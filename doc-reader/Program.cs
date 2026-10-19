using doc_reader.Data;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("ChatDatabase")
    ?? throw new InvalidOperationException(
        "ConnectionStrings:ChatDatabase is required. Configure PostgreSQL using the environment variable " +
        "ConnectionStrings__ChatDatabase.");

builder.Services.AddDbContext<ChatDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddSingleton<RagPipeline>();
builder.Services.AddScoped<doc_reader.Services.ChatService>();
builder.Services.AddControllers();

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var database = scope.ServiceProvider.GetRequiredService<ChatDbContext>();
    await database.Database.MigrateAsync();
}

await using var localServices = await LocalDependencyManager.StartIfEnabledAsync(
    app.Logger,
    app.Lifetime.ApplicationStopping);

var documentRoot = Path.GetFullPath(
    Environment.GetEnvironmentVariable("DOCUMENT_ROOT")
    ?? Path.Combine(AppContext.BaseDirectory, "documents"));
Directory.CreateDirectory(documentRoot);
var rag = app.Services.GetRequiredService<RagPipeline>();

app.MapGet("/", () => Results.Ok(new
{
    service = "doc-reader",
    endpoints = new[] { "POST /query", "GET /api/chats", "POST /api/chats" }
}));

app.MapPost("/query", async (QueryRequest request, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.Prompt))
    {
        return Results.BadRequest(new { error = "The prompt field is required." });
    }

    var failedStep = request.UseDocuments
        ? "indexing the documents folder and generating an answer"
        : "generating an answer with the model";
    try
    {
        if (!request.UseDocuments)
        {
            var answer = await rag.QueryModelAsync(request.Prompt, cancellationToken);
            return Results.Ok(new QueryResponse(answer, false, 0, Array.Empty<string>()));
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

        var documentAnswer = await rag.QueryDocumentsAsync(request.Prompt, documents, cancellationToken);
        return Results.Ok(new QueryResponse(
            documentAnswer,
            true,
            documents.Count,
            documents.Select(document => document.Source).ToArray()));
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

app.MapControllers();
app.Run();

internal sealed record QueryRequest(string? Prompt, bool UseDocuments = true);

internal sealed record QueryResponse(string Answer, bool UsedDocuments, int DocumentsSearched, IReadOnlyList<string> Sources);
