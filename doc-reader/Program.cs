using doc_reader.Data;
using Microsoft.EntityFrameworkCore;
using doc_reader.Data.Entities;
using doc_reader.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;

var builder = WebApplication.CreateBuilder(args);
doc_reader.SecretConfiguration.AddSecretFiles(builder.Configuration);
var trustedProxyNetworks = builder.Configuration["TRUSTED_PROXY_NETWORKS"];
if (!string.IsNullOrWhiteSpace(trustedProxyNetworks))
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = 1;
        options.RequireHeaderSymmetry = true;
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var network in trustedProxyNetworks.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
    });
}

var connectionString = builder.Configuration.GetConnectionString("ChatDatabase")
    ?? throw new InvalidOperationException(
        "ConnectionStrings:ChatDatabase is required. Configure PostgreSQL using the environment variable " +
        "ConnectionStrings__ChatDatabase or ConnectionStrings__ChatDatabase_FILE.");

builder.Services.AddDbContext<ChatDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddSingleton<RagPipeline>();
builder.Services.AddScoped<doc_reader.Services.ChatService>();
builder.Services.AddControllers();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<IPasswordHasher<AppUser>, PasswordHasher<AppUser>>();
builder.Services.AddDataProtection().SetApplicationName("doc-reader")
    .PersistKeysToFileSystem(new DirectoryInfo(builder.Configuration["DataProtection:KeyPath"]
        ?? Path.Combine(builder.Environment.ContentRootPath, ".keys")));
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
    options.Cookie.SecurePolicy = builder.Configuration.GetValue<bool>("AUTH_REQUIRE_HTTPS")
        ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
    options.SlidingExpiration = false;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
    options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
    options.Events.OnValidatePrincipal = context => context.HttpContext.RequestServices
        .GetRequiredService<AccountService>().ValidateSessionAsync(context);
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

var app = builder.Build();
if (!string.IsNullOrWhiteSpace(trustedProxyNetworks)) app.UseForwardedHeaders();

await using (var scope = app.Services.CreateAsyncScope())
{
    var database = scope.ServiceProvider.GetRequiredService<ChatDbContext>();
    await database.Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<AccountService>().BootstrapAsync(app.Configuration);
}

app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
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
            await context.Response.WriteAsJsonAsync(new { error = "Недействительный токен защиты запроса. Обновите страницу." });
            return;
        }
    }
    await next(context);
});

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
            detail: $"Failed while {failedStep}: {exception.Message}",
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}).RequireAuthorization();

app.MapControllers();
app.Run();

internal sealed record QueryRequest(string? Prompt, bool UseDocuments = true);

internal sealed record QueryResponse(string Answer, bool UsedDocuments, int DocumentsSearched, IReadOnlyList<string> Sources);
