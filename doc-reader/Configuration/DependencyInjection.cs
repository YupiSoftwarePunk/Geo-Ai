using doc_reader.Api.Pagination;
using doc_reader.Api.OpenApi;
using doc_reader.Api.Errors;
using doc_reader.Application.Options;
using doc_reader.Infrastructure;
using doc_reader.Application.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using doc_reader.Infrastructure.Health;
using System.Threading.RateLimiting;
using doc_reader.Infrastructure.Configuration;

using doc_reader.Application.Contracts;
using doc_reader.Api.Authentication;
using doc_reader.Application.Authorization;
using doc_reader.Api.Filters;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using doc_reader.Infrastructure.Logging;

namespace doc_reader.Api.Configuration;

public static class DependencyInjection
{
    public static void AddBackend(this WebApplicationBuilder builder, string connectionString, BackendOptions backendOptions, HealthProbeOptions healthProbes)
    {
        builder.Services.AddBackendForwardedHeaders(builder.Configuration);
        var outboxLimitText = builder.Configuration["AUDIT_FAILURE_OUTBOX_MAX_BYTES"];
        long? outboxLimit = null;
        if (!string.IsNullOrWhiteSpace(outboxLimitText))
        {
            if (!long.TryParse(outboxLimitText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) || value <= 0)
                throw new ApplicationConfigurationException("AUDIT_FAILURE_OUTBOX_MAX_BYTES must be a positive integer.");
            outboxLimit = value;
        }
        builder.Services.AddSingleton(new doc_reader.Infrastructure.Hosting.AuditFailureBufferOptions(outboxLimit));
        builder.Services.AddInfrastructure(connectionString, backendOptions, healthProbes);
        builder.Services.AddSingleton(new ChatHistoryOptions(backendOptions.Rag.HistoryMessages));
        builder.Services.AddSingleton(new PromptInputLimits(backendOptions.Model.ContextLength, backendOptions.Model.MaxOutputTokens, backendOptions.Model.ContextOverheadTokens));
        if ((long)backendOptions.Model.ContextLength - backendOptions.Model.MaxOutputTokens - backendOptions.Model.ContextOverheadTokens <= 0)
            throw new ApplicationConfigurationException("INFERENCE_MAX_OUTPUT_TOKENS and INFERENCE_CONTEXT_OVERHEAD_TOKENS must leave room for input.");
        builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
        builder.Services.AddScoped<QueryService>();
        builder.Services.AddScoped<ChatService>();
        builder.Services.AddScoped<DocumentFileService>();
        builder.Services.AddScoped<DocumentRegistrationService>();
        builder.Services.AddScoped<MessageRequestService>();
        builder.Services.AddSingleton(backendOptions.Pagination);
        builder.Services.AddControllers(options =>
        {
            options.Filters.Add<PaginationValidationFilter>();
            options.Filters.Add<DocumentLinksFilter>();
        }).AddApiErrors();
        builder.Services.AddBackendOpenApi();
        builder.Services.AddSingleton(new doc_reader.Api.Fixtures.ApiFixtureOptions(builder.Configuration.GetValue<bool>("API_FIXTURES_ENABLED")));
        builder.Services.AddSingleton<doc_reader.Api.Fixtures.ApiFixtureResponses>();
        // Framework request and SQL logs can include raw URLs, query strings or database values.
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.None);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Routing.EndpointMiddleware", LogLevel.None);
        builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.None);
        builder.Logging.AddSimpleConsole(options => options.IncludeScopes = true);
        builder.Services.Replace(ServiceDescriptor.Singleton<ILoggerFactory>(provider =>
            new SafeLoggerFactory(new LoggerFactory(provider.GetServices<ILoggerProvider>(),
                provider.GetRequiredService<IOptionsMonitor<LoggerFilterOptions>>(),
                provider.GetRequiredService<IOptions<LoggerFactoryOptions>>(),
                provider.GetService<IExternalScopeProvider>() ?? new LoggerExternalScopeProvider()))));
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<AccountService>();
        builder.Services.AddSingleton(backendOptions.Sessions);
        builder.Services.AddSingleton(backendOptions.LoginProtection);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddScoped<GroupMembershipService>();
        builder.Services.AddScoped<IdentityCatalogService>();
        builder.Services.AddScoped<UserRoleService>();
        builder.Services.AddScoped<AgentConfigurationService>();
        builder.Services.AddScoped<AgentChatService>();
        builder.Services.AddScoped<AgentMessageService>();
        static int? OptionalPositiveLimit(IConfiguration configuration, string key)
        {
            var text = configuration[key];
            if (string.IsNullOrWhiteSpace(text)) return null;
            return int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) && value > 0
                ? value : throw new ApplicationConfigurationException($"{key} must be a positive integer.");
        }
        if (OptionalPositiveLimit(builder.Configuration, "HTTP_MAX_REQUEST_BODY_BYTES") is int requestBytes)
            builder.WebHost.ConfigureKestrel(server => server.Limits.MaxRequestBodySize = requestBytes);
        builder.Services.AddSingleton(new ChatExportLimits(
            OptionalPositiveLimit(builder.Configuration, "CHAT_EXPORT_MAX_MESSAGES"),
            OptionalPositiveLimit(builder.Configuration, "CHAT_EXPORT_MAX_UTF8_BYTES")));
        builder.Services.AddSingleton(new doc_reader.Application.Models.GeologicalDraftLimits(
            OptionalPositiveLimit(builder.Configuration, "GEOLOGICAL_DRAFT_MAX_DOCUMENTS"),
            OptionalPositiveLimit(builder.Configuration, "GEOLOGICAL_DRAFT_MAX_FRAGMENTS"),
            OptionalPositiveLimit(builder.Configuration, "GEOLOGICAL_DRAFT_MAX_CHARACTERS")));
        builder.Services.AddScoped<GeologicalDraftGenerationService>();
        builder.Services.AddScoped<ToolExecutionService>();
        builder.Services.AddSingleton<doc_reader.Api.Serialization.AgentChatExportWriter>();
        builder.Services.AddScoped<KnowledgeSourceService>();
        builder.Services.AddScoped<ProcessingJobService>();
        builder.Services.AddScoped<DocumentCatalogService>();
        var samplingRowLimit = OptionalPositiveLimit(builder.Configuration, "SAMPLING_ANALYSIS_MAX_ROWS");
        var samplingSnapshotLimit = OptionalPositiveLimit(builder.Configuration, "SAMPLING_ANALYSIS_MAX_SNAPSHOT_CHARACTERS");
        builder.Services.AddScoped(provider => new SamplingAnalysisService(provider.GetRequiredService<IDocumentCatalogStore>(), samplingRowLimit, samplingSnapshotLimit));
        builder.Services.AddScoped(provider => new ToolCatalog(provider.GetRequiredService<SamplingAnalysisService>(),
            provider.GetRequiredService<IAgentMessageStore>(), provider.GetRequiredService<IAgentDocumentStore>()));
        builder.Services.AddScoped<DocumentDownloadService>();
        static int? RetentionValue(IConfiguration configuration, string key)
        {
            var text = configuration[key];
            if (string.IsNullOrWhiteSpace(text)) return null;
            return int.TryParse(text, out var value) && value > 0 ? value : throw new ApplicationConfigurationException($"{key} must be a positive integer.");
        }
        var auditRetention = new doc_reader.Infrastructure.Hosting.AuditRetentionOptions(
            RetentionValue(builder.Configuration, "AUDIT_RETENTION_DAYS"),
            RetentionValue(builder.Configuration, "AUDIT_RETENTION_INTERVAL_SECONDS"),
            RetentionValue(builder.Configuration, "AUDIT_RETENTION_BATCH_SIZE"),
            builder.Configuration["AUDIT_RETENTION_CONNECTION_STRING"]);
        try { auditRetention.Validate(); }
        catch (ArgumentException) { throw new ApplicationConfigurationException("Audit retention settings must be configured together and use valid positive values."); }
        builder.Services.AddSingleton(auditRetention);
        builder.Services.AddScoped<AuditService>();
        builder.Services.AddScoped<DepartmentService>();
        builder.Services.AddDataProtection().SetApplicationName("doc-reader")
            .PersistKeysToFileSystem(new DirectoryInfo(backendOptions.Storage.KeyPath));
        builder.Services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.Cookie.Name = "doc-reader.csrf";
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = backendOptions.RequireHttps ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
        });
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
        {
            options.Cookie.Name = "doc-reader.session";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = backendOptions.RequireHttps
                ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
            options.SlidingExpiration = false;
            options.ExpireTimeSpan = backendOptions.Sessions.Lifetime;
            options.Events.OnRedirectToLogin = context => ApiErrors.WriteAsync(context.HttpContext, ApiErrors.AuthenticationRequired);
            options.Events.OnRedirectToAccessDenied = context => ApiErrors.WriteAsync(context.HttpContext, ApiErrors.AccessDenied);
            options.Events.OnValidatePrincipal = CookieSessionValidation.ValidateAsync;
        });
        builder.Services.AddOptions<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme)
            .Configure<TimeProvider>((options, clock) => options.TimeProvider = clock);
        builder.Services.AddBackendAuthorization();
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = 429;
            options.OnRejected = async (context, _) => await ApiErrors.WriteAsync(context.HttpContext, ApiErrors.RateLimitExceeded);
            options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = backendOptions.LoginProtection.RatePermitLimit, Window = backendOptions.LoginProtection.RateWindow, QueueLimit = 0 }));
        });

    }
}
