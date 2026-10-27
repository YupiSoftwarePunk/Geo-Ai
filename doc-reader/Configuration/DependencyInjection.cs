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
using Microsoft.AspNetCore.HttpOverrides;

namespace doc_reader.Api.Configuration;

public static class DependencyInjection
{
    public static void AddBackend(this WebApplicationBuilder builder, string connectionString, BackendOptions backendOptions, HealthProbeOptions healthProbes)
    {
        var trustedProxyNetworks = builder.Configuration["TRUSTED_PROXY_NETWORKS"];
        if (!string.IsNullOrWhiteSpace(trustedProxyNetworks))
        {
            var networks = new List<System.Net.IPNetwork>();
            foreach (var network in trustedProxyNetworks.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (!System.Net.IPNetwork.TryParse(network, out var parsed))
                    throw new ApplicationConfigurationException("TRUSTED_PROXY_NETWORKS must contain comma-separated IP networks in CIDR notation. Configuration value omitted.");
                networks.Add(parsed);
            }
            if (networks.Count == 0)
                throw new ApplicationConfigurationException("TRUSTED_PROXY_NETWORKS must contain at least one IP network. Configuration value omitted.");
            builder.Services.Configure<ForwardedHeadersOptions>(options =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                options.ForwardLimit = 1;
                options.RequireHeaderSymmetry = true;
                options.KnownProxies.Clear();
                options.KnownIPNetworks.Clear();
                foreach (var network in networks) options.KnownIPNetworks.Add(network);
            });
        }
        builder.Services.AddInfrastructure(connectionString, backendOptions, healthProbes);
        builder.Services.AddSingleton(new ChatHistoryOptions(backendOptions.Rag.HistoryMessages));
        builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
        builder.Services.AddScoped<QueryService>();
        builder.Services.AddScoped<ChatService>();
        builder.Services.AddSingleton(backendOptions.Pagination);
        builder.Services.AddControllers(options => options.Filters.Add<PaginationValidationFilter>()).AddApiErrors();
        builder.Services.AddBackendOpenApi();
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
            options.Events.OnRedirectToLogin = context => ApiErrors.WriteAsync(context.HttpContext, ApiErrors.AuthenticationRequired);
            options.Events.OnRedirectToAccessDenied = context => ApiErrors.WriteAsync(context.HttpContext, ApiErrors.AccessDenied);
            options.Events.OnValidatePrincipal = CookieSessionValidation.ValidateAsync;
        });
        builder.Services.AddAuthorization(options => options.FallbackPolicy =
            new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = 429;
            options.OnRejected = async (context, _) => await ApiErrors.WriteAsync(context.HttpContext, ApiErrors.RateLimitExceeded);
            options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });

    }
}
