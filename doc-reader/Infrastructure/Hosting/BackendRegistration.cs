using doc_reader.Data;
using Microsoft.EntityFrameworkCore;
using doc_reader.Data.Entities;
using doc_reader.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using doc_reader.Infrastructure.Health;
using System.Threading.RateLimiting;
using doc_reader.Infrastructure.Configuration;

using doc_reader.Services.Abstractions;
using doc_reader.Infrastructure.Persistence;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.AI;

namespace doc_reader.Infrastructure.Hosting;

public static class BackendRegistration
{
    public static void AddBackend(this WebApplicationBuilder builder, string connectionString, BackendOptions backendOptions, HealthProbeOptions healthProbes)
    {
        builder.Services.AddDbContext<ChatDbContext>(options => options.UseNpgsql(connectionString));
        builder.Services.AddSingleton(backendOptions);
        builder.Services.AddSingleton(new ChatHistoryOptions(backendOptions.Rag.HistoryMessages));
        builder.Services.AddSingleton<IAnswerGenerator, RagPipeline>();
        builder.Services.AddSingleton<IDocumentLibrary, FileDocumentLibrary>();
        builder.Services.AddScoped<IChatStore, EfChatStore>();
        builder.Services.AddScoped<IAccountStore, EfAccountStore>();
        builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
        builder.Services.AddScoped<QueryService>();
        builder.Services.AddScoped<ChatService>();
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
            options.Events.OnValidatePrincipal = CookieSessionValidation.ValidateAsync;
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
    }
}
