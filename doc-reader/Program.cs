using doc_reader.Data;
using Microsoft.EntityFrameworkCore;
using doc_reader.Data.Entities;
using doc_reader.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using doc_reader.Infrastructure.Health;
using System.Threading.RateLimiting;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Diagnostics;
using doc_reader.Controllers;
using Microsoft.AspNetCore.Mvc.Controllers;

try
{
    LocalEnvironment.Load();
}
catch (ApplicationConfigurationException exception)
{
    Console.Error.WriteLine($"Configuration error: {exception.Message}");
    Environment.ExitCode = 1;
    return;
}
var builder = WebApplication.CreateBuilder(args);

string connectionString;
HealthProbeOptions healthProbes;
BackendOptions backendOptions;
try
{
    connectionString = DatabaseConfiguration.GetConnectionString(builder.Configuration);
    backendOptions = BackendOptions.Read(builder.Configuration, builder.Environment.ContentRootPath);
    healthProbes = HealthProbeOptions.FromConfiguration(builder.Configuration, backendOptions.Endpoints);
    backendOptions.Storage.Prepare();
}
catch (ApplicationConfigurationException exception)
{
    Console.Error.WriteLine($"Configuration error: {exception.Message}");
    Environment.ExitCode = 1;
    return;
}

builder.Services.AddDbContext<ChatDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddSingleton(backendOptions);
builder.Services.AddSingleton<RagPipeline>();
builder.Services.AddScoped<doc_reader.Services.ChatService>();
builder.Services.AddControllers();
builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
    context.ProblemDetails.Extensions["requestId"] = context.HttpContext.TraceIdentifier);
builder.Logging.AddSimpleConsole(options => options.IncludeScopes = true);
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<IPasswordHasher<AppUser>, PasswordHasher<AppUser>>();
builder.Services.AddDataProtection().SetApplicationName("doc-reader")
    .PersistKeysToFileSystem(new DirectoryInfo(backendOptions.Storage.KeyPath));
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.Name = "doc-reader.csrf";
    options.Cookie.SameSite = SameSiteMode.Strict;
});
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
    options.Cookie.Name = "doc-reader.session";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = backendOptions.RequireHttps
        ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
    options.SlidingExpiration = false;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
    options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
    options.Events.OnValidatePrincipal = context =>
    {
        // Anonymous health probes must not query the session database, even when a browser sends a cookie.
        if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>()?.ControllerTypeInfo.AsType() == typeof(HealthController))
            return Task.CompletedTask;
        return context.HttpContext.RequestServices.GetRequiredService<AccountService>().ValidateSessionAsync(context);
    };
});
builder.Services.AddAuthorization(options => options.FallbackPolicy =
    new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

builder.Services.AddServiceHealth(healthProbes);

var app = builder.Build();

try
{
    await using var scope = app.Services.CreateAsyncScope();
    var database = scope.ServiceProvider.GetRequiredService<ChatDbContext>();
    await database.Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<AccountService>().BootstrapAsync(app.Configuration);
}
catch (ApplicationConfigurationException exception)
{
    Console.Error.WriteLine($"Configuration error: {exception.Message}");
    Environment.ExitCode = 1;
    return;
}

// Correlation must cover routing, authentication and all early rejections.
app.UseMiddleware<RequestDiagnosticsMiddleware>();
app.UseRouting();

// 2. Аутентификация и авторизация
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

// 3. Кастомный middleware безопасности
app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-store";
    if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) &&
        !HttpMethods.IsOptions(context.Request.Method))
    {
        try { await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context); }
        catch (AntiforgeryValidationException)
        {
            context.Response.StatusCode = 400;
            await context.Response.WriteAsJsonAsync(new { error = "Недействительный токен защиты запроса. Обновите страницу.", requestId = context.TraceIdentifier });
            return;
        }
    }
    await next(context);
});

await using var localServices = await LocalDependencyManager.StartIfEnabledAsync(
    backendOptions, app.Logger,
    app.Lifetime.ApplicationStopping);

var documentRoot = backendOptions.Storage.DocumentRoot;
var rag = app.Services.GetRequiredService<RagPipeline>();

app.MapGet("/", () => Results.Ok(new
{
    service = "doc-reader",
    endpoints = new[] { "POST /query", "GET /api/chats", "POST /api/chats" }
})).AllowAnonymous();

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
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}).RequireAuthorization();

// 4. Маппинг контроллеров (включает HealthController с путями /health/live и /health/ready)
app.MapControllers();

app.Run();

internal sealed record QueryRequest(string? Prompt, bool UseDocuments = true);

internal sealed record QueryResponse(string Answer, bool UsedDocuments, int DocumentsSearched, IReadOnlyList<string> Sources);
