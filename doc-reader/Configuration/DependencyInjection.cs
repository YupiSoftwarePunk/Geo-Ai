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

namespace doc_reader.Api.Configuration;

public static class DependencyInjection
{
    public static void AddBackend(this WebApplicationBuilder builder, string connectionString, BackendOptions backendOptions, HealthProbeOptions healthProbes)
    {
        builder.Services.AddInfrastructure(connectionString, backendOptions, healthProbes);
        builder.Services.AddSingleton(new ChatHistoryOptions(backendOptions.Rag.HistoryMessages));
        builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
        builder.Services.AddScoped<QueryService>();
        builder.Services.AddScoped<ChatService>();
        builder.Services.AddControllers();
        builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
            context.ProblemDetails.Extensions["requestId"] = context.HttpContext.TraceIdentifier);
        builder.Logging.AddSimpleConsole(options => options.IncludeScopes = true);
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<AccountService>();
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

    }
}
