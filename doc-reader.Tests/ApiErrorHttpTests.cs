using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using doc_reader.Api.Configuration;
using doc_reader.Application.Contracts;
using doc_reader.Application.Services;
using doc_reader.Application.DTO.Accounts;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Errors;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Health;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;
using State = doc_reader.Tests.ApplicationServicesTests.State;
using FakeGenerator = doc_reader.Tests.ApplicationServicesTests.FakeGenerator;
using FakeDocuments = doc_reader.Tests.ApplicationServicesTests.FakeDocuments;

namespace doc_reader.Tests;

public sealed class ApiErrorHttpTests
{
    [Theory]
    [InlineData("/missing", 404, "not_found")]
    [InlineData("/api/chats/10000000-0000-0000-0000-000000000001", 404, "chat_not_found")]
    [InlineData("/api/users/10000000-0000-0000-0000-000000000001/chats", 404, "user_not_found")]
    [InlineData("/tests/throw", 500, "internal_error")]
    [InlineData("/tests/unconfigured", 503, "feature_not_configured")]
    [InlineData("/tests/large", 413, "request_too_large")]
    [InlineData("/query", 405, "method_not_allowed")]
    public async Task RoutingAndUnhandledErrorsUseTheSameEnvelope(string path, int status, string code)
    {
        await using var host = await TestHost.StartAsync();
        await host.LoginAsync();
        host.Client.DefaultRequestHeaders.Accept.ParseAdd("text/html");
        using var response = await host.SendAsync(HttpMethod.Get, path);
        await AssertErrorAsync(response, status, code);
        if (status == 405) Assert.Contains("POST", response.Content.Headers.Allow);
    }

    [Fact]
    public async Task MissingAuthenticationUsesCookieChallengeEnvelope()
    {
        await using var host = await TestHost.StartAsync();
        using var response = await host.SendAsync(HttpMethod.Get, "/api/auth/me");
        await AssertErrorAsync(response, 401, "authentication_required");
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task InvalidCredentialsDoNotDiscloseAccountDetails()
    {
        await using var host = await TestHost.StartAsync();
        using var response = await host.SendAsync(HttpMethod.Post, "/api/auth/login", "{\"username\":\"missing\",\"password\":\"SYNTHETIC_SECRET\"}");
        await AssertErrorAsync(response, 401, "invalid_credentials");
    }

    [Fact]
    public async Task ForbiddenRoleUsesCookieForbidEnvelope()
    {
        await using var host = await TestHost.StartAsync();
        await host.LoginAsync("user");
        using var response = await host.SendAsync(HttpMethod.Get, "/api/users");
        await AssertErrorAsync(response, 403, "access_denied");
    }

    [Fact]
    public async Task ConfigurationAuthorDeletionReturnsSafeConflictAndPreservesTheAccount()
    {
        await using var host = await TestHost.StartAsync();
        await host.LoginAsync();
        var author = new AppUser { Username = "author", NormalizedUsername = "AUTHOR", Role = "admin", PasswordHash = "not-used" };
        host.State.Users.Add(author);
        host.State.ConfigurationAuthorId = author.Id;
        using var response = await host.SendAsync(HttpMethod.Delete, $"/api/users/{author.Id}");
        await AssertErrorAsync(response, 409, "user_has_configuration_history");
        Assert.Contains(author, host.State.Users);
        Assert.False(host.State.TransactionCommitted);
    }

    [Fact]
    public async Task CsrfRejectionHasStableCode()
    {
        await using var host = await TestHost.StartAsync();
        using var response = await host.SendAsync(HttpMethod.Post, "/api/auth/login", "{}", csrf: false);
        await AssertErrorAsync(response, 400, "invalid_csrf_token");
    }

    [Theory]
    [InlineData("{\"prompt\":\"hello\",\"useDocuments\":false,\"contextTokens\":4097}", "contextTokens")]
    [InlineData("{\"prompt\":\"hello\",\"contextTokens\":\"SYNTHETIC_SECRET\"}", "contextTokens")]
    [InlineData("{\"prompt\":\"   \"}", "prompt")]
    [InlineData("{\"SYNTHETIC_SECRET\":", "body")]
    [InlineData("{\"prompt\":\"hello\",\"CONTEXTTOKENS\":\"SYNTHETIC_SECRET\"}", "contextTokens")]
    public async Task ValidationUsesSafeCamelCaseFieldsWithoutSubmittedValues(string json, string field)
    {
        await using var host = await TestHost.StartAsync();
        await host.LoginAsync();
        var chat = await host.CreateChatAsync();
        using var response = await host.SendAsync(HttpMethod.Post, $"/api/chats/{chat.Id}/messages", json);
        var error = await AssertErrorAsync(response, 400, "validation_failed");
        Assert.Contains(field, error.Errors!.Keys);
        Assert.Empty(host.State.Messages);
        Assert.Equal(0, host.Generator.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AuditStoreFailureDoesNotReplaceOriginalHttpError(bool canceled)
    {
        var audit = new FailingAuditWriter(canceled);
        await using var host = await TestHost.StartAsync(configureServices: services => services.AddSingleton<IAuditFailureWriter>(audit));
        await host.LoginAsync();
        using (var failure = await host.SendAsync(HttpMethod.Get, "/tests/throw?prompt=FULL_DIALOG_SECRET"))
            await AssertErrorAsync(failure, 500, "internal_error");
        using (var unavailable = await host.SendAsync(HttpMethod.Post, "/query", """{"prompt":"FULL_DIALOG_SECRET","useDocuments":false}"""))
            await AssertErrorAsync(unavailable, 503, "query_failed");
        Assert.True(audit.Calls >= 2);
        var buffer = Assert.IsType<doc_reader.Infrastructure.Hosting.AuditFailureBuffer>(host.Services.GetRequiredService<IAuditFailureBuffer>());
        Assert.Equal(2, buffer.PendingCount);
        Assert.Equal(0, buffer.RejectedCount);
    }

    private sealed class FailingAuditWriter(bool canceled) : IAuditFailureWriter
    {
        public int Calls { get; private set; }
        public Task WriteAsync(Guid? actorId, string requestId, CancellationToken token)
        {
            Calls++;
            throw canceled ? new OperationCanceledException("DATABASE_SECRET") : new InvalidOperationException("DATABASE_SECRET");
        }
    }

    [Fact]
    public async Task QueryStringBindingDoesNotEchoInvalidValue()
    {
        await using var host = await TestHost.StartAsync();
        await host.LoginAsync();
        var chat = await host.CreateChatAsync();
        using var response = await host.SendAsync(HttpMethod.Get, $"/api/chats/{chat.Id}/messages?limit=SYNTHETIC_SECRET");
        var error = await AssertErrorAsync(response, 400, "validation_failed");
        Assert.Contains("limit", error.Errors!.Keys);
    }

    [Fact]
    public async Task UnsupportedBodyTypeUsesEnvelope()
    {
        await using var host = await TestHost.StartAsync();
        await host.LoginAsync();
        using var response = await host.SendAsync(HttpMethod.Post, "/query", "hello", contentType: "text/plain");
        await AssertErrorAsync(response, 415, "unsupported_media_type");
    }

    [Fact]
    public async Task DuplicateLoginAndOwnAccountDeletionHaveSpecificCodes()
    {
        await using var host = await TestHost.StartAsync();
        await host.LoginAsync();
        using var duplicate = await host.SendAsync(HttpMethod.Post, "/api/users", "{\"username\":\"ADMIN\",\"password\":\"audit-only-password\",\"role\":\"user\"}");
        await AssertErrorAsync(duplicate, 409, "username_already_exists");
        using var ownAccount = await host.SendAsync(HttpMethod.Delete, $"/api/users/{host.State.UserId}");
        await AssertErrorAsync(ownAccount, 403, "own_account_deletion_forbidden");
    }

    [Fact]
    public async Task QueryAndChatFailuresHideProviderDetails()
    {
        await using var host = await TestHost.StartAsync();
        await host.LoginAsync();
        using var query = await host.SendAsync(HttpMethod.Post, "/query", "{\"prompt\":\"hello\",\"useDocuments\":false}");
        await AssertErrorAsync(query, 503, "query_failed");
        var chat = await host.CreateChatAsync();
        using var message = await host.SendAsync(HttpMethod.Post, $"/api/chats/{chat.Id}/messages", "{\"prompt\":\"hello\",\"useDocuments\":false}");
        await AssertErrorAsync(message, 503, "chat_generation_failed");
        Assert.Equal(2, host.State.Messages.Count);
    }

    [Fact]
    public async Task EmptyLibraryKeepsSupportedExtensionsInUnifiedError()
    {
        await using var host = await TestHost.StartAsync();
        await host.LoginAsync();
        using var response = await host.SendAsync(HttpMethod.Post, "/query", "{\"prompt\":\"hello\",\"useDocuments\":true}");
        var error = await AssertErrorAsync(response, 400, "no_readable_documents");
        Assert.Contains(".txt", error.SupportedExtensions!);
    }

    [Fact]
    public async Task ProductionLoginRateLimitUsesEnvelope()
    {
        await using var host = await TestHost.StartAsync();
        for (var attempt = 0; attempt < 20; attempt++)
        {
            using var denied = await host.SendAsync(HttpMethod.Post, "/api/auth/login", "{\"username\":\"missing\",\"password\":\"wrong\"}");
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        }
        using var limited = await host.SendAsync(HttpMethod.Post, "/api/auth/login", "{\"username\":\"missing\",\"password\":\"wrong\"}");
        await AssertErrorAsync(limited, 429, "rate_limit_exceeded");
    }

    [Fact]
    public async Task InvalidRequestIdIsReplacedInBothHeaderAndBody()
    {
        await using var host = await TestHost.StartAsync();
        host.RequestId = "SYNTHETIC_SECRET with spaces";
        using var response = await host.SendAsync(HttpMethod.Get, "/api/auth/me");
        var error = await AssertErrorAsync(response, 401, "authentication_required");
        Assert.True(Guid.TryParseExact(error.RequestId, "N", out _));
    }

    private static async Task<ApiErrorResponse> AssertErrorAsync(HttpResponseMessage response, int status, string code)
    {
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("SYNTHETIC_SECRET", body);
        using var json = JsonDocument.Parse(body);
        foreach (var forbidden in new[] { "detail", "exception", "stackTrace", "traceId", "error" })
            Assert.False(json.RootElement.TryGetProperty(forbidden, out _));
        var error = JsonSerializer.Deserialize<ApiErrorResponse>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(code, error.Code);
        Assert.Equal(status, error.Status);
        Assert.Equal($"urn:doc-reader:error:{code}", error.Type);
        Assert.False(string.IsNullOrWhiteSpace(error.Title));
        Assert.Equal(response.Headers.GetValues("X-Request-ID").Single(), error.RequestId);
        return error;
    }

    internal sealed class TestHost(WebApplication app, HttpClient client, string directory, State state, FakeGenerator generator) : IAsyncDisposable
    {
        public HttpClient Client => client;
        public IServiceProvider Services => app.Services;
        public State State => state;
        public FakeGenerator Generator => generator;
        public string RequestId { get; set; } = "error-contract-test";
        private readonly CookieContainer _cookies = new();
        internal string CookieHeader => _cookies.GetCookieHeader(client.BaseAddress!);

        public static async Task<TestHost> StartAsync(doc_reader.Application.Options.PaginationOptions? pagination = null, bool failGeneration = true, HealthCheckService? healthChecks = null, Action<IServiceCollection>? configureServices = null,
            doc_reader.Application.Options.SessionLifetimeOptions? sessionLifetime = null,
            doc_reader.Application.Options.LoginProtectionOptions? loginProtection = null,
            ILoggerProvider? logProvider = null, bool requireHttps = false, string? trustedProxyNetworks = null)
        {
            var directory = Path.Combine(Path.GetTempPath(), "geo-ai-errors-" + Guid.NewGuid().ToString("N"));
            var options = TestInferenceLimits.WithIndexing(BackendOptions.Read(new ConfigurationBuilder().Build(), directory)) with
            {
                Storage = new StorageOptions(Path.Combine(directory, "documents"), Path.Combine(directory, "keys")),
                Pagination = pagination ?? doc_reader.Application.Options.PaginationOptions.Default,
                Sessions = sessionLifetime ?? doc_reader.Application.Options.SessionLifetimeOptions.Default,
                LoginProtection = loginProtection ?? doc_reader.Application.Options.LoginProtectionOptions.Default,
                RequireHttps = requireHttps
            };
            options.Storage.Prepare();
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["TRUSTED_PROXY_NETWORKS"] = trustedProxyNetworks });
            builder.Services.AddBackendForwardedHeaders(builder.Configuration);
            builder.AddBackend("Host=127.0.0.1;Database=unused;Username=test", options, HealthProbeOptions.FromConfiguration(new ConfigurationBuilder().Build(), options.Endpoints));
            builder.Services.AddControllers().AddApplicationPart(typeof(doc_reader.Api.Controllers.AuthController).Assembly);
            var state = new State();
            var generator = new FakeGenerator { Error = failGeneration ? new InvalidOperationException("SYNTHETIC_SECRET") : null };
            builder.Services.AddSingleton<IAccountStore>(state);
            builder.Services.AddSingleton<IChatStore>(state);
            builder.Services.AddSingleton<IAnswerGenerator>(generator);
            builder.Services.AddSingleton<IDocumentLibrary>(new FakeDocuments());
            builder.Services.AddSingleton<IDocumentCatalogStore, EmptyDocumentCatalogStore>();
            builder.Services.AddSingleton<IAgentConfigurationStore, EmptyAgentStore>();
            builder.Services.AddSingleton<IAgentChatStore, EmptyAgentStore>();
            builder.Services.AddSingleton<IAgentMessageStore, EmptyAgentStore>();
            builder.Services.AddSingleton<IChatOperationLock>(ChatMessageLock.Shared);
            builder.Services.AddSingleton<ISamplingContextStore, EmptySamplingContextStore>();
            builder.Services.AddSingleton<IKnowledgeSourceStore, EmptyKnowledgeSourceStore>();
            builder.Services.AddSingleton<IProcessingJobStore, EmptyProcessingJobStore>();
            builder.Services.AddSingleton<IDocumentProcessingStore, EmptyDocumentProcessingStore>();
            builder.Services.AddSingleton(TestDocumentLimits.Settings);
            builder.Services.AddSingleton(new doc_reader.Application.Options.ChatExportLimits(100, 100_000));
            builder.Services.AddSingleton<ISystemAdministrationStore, EmptySystemAdministration>();
            builder.Services.AddSingleton<ISystemHealth, EmptySystemAdministration>();
            builder.Services.AddSingleton<IAuditStore, EmptyAuditStore>();
            builder.Services.AddSingleton<IAuditFailureWriter, EmptyAuditFailureWriter>();
            builder.Services.AddSingleton<IIdentityCatalogStore, EmptyIdentityCatalogStore>();
            if (healthChecks is not null) builder.Services.AddSingleton(healthChecks);
            configureServices?.Invoke(builder.Services);
            builder.Logging.ClearProviders();
            if (logProvider is not null) builder.Logging.AddProvider(logProvider).AddFilter((_, _) => true);
            var app = builder.Build();
            app.UseBackend();
            app.MapControllers();
            doc_reader.Api.OpenApi.OpenApiConfiguration.MapBackendOpenApi(app);
            app.MapGet("/tests/throw", (Func<IResult>)(() => throw new InvalidOperationException("SYNTHETIC_SECRET"))).ExcludeFromDescription();
            app.MapGet("/tests/unconfigured", (Func<IResult>)(() => throw new doc_reader.Application.Exceptions.FeatureNotConfiguredException())).ExcludeFromDescription();
            app.MapGet("/tests/large", (Func<IResult>)(() => throw new BadHttpRequestException("SYNTHETIC_SECRET", 413))).ExcludeFromDescription();
            await app.StartAsync();
            var client = app.GetTestClient();
            if (requireHttps) client.BaseAddress = new Uri("https://localhost");
            return new TestHost(app, client, directory, state, generator);
        }

        public async Task LoginAsync(string role = "admin")
        {
            var user = new AppUser { Id = state.UserId, Username = "admin", NormalizedUsername = "ADMIN", Role = role };
            using (var scope = app.Services.CreateScope())
                user.PasswordHash = scope.ServiceProvider.GetRequiredService<IUserPasswordHasher>().Hash(user, "audit-only-password");
            state.Users.Add(user);
            using var response = await SendAsync(HttpMethod.Post, "/api/auth/login", "{\"username\":\"admin\",\"password\":\"audit-only-password\"}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        public async Task<ChatSummaryResponse> CreateChatAsync()
        {
            using var response = await SendAsync(HttpMethod.Post, "/api/chats", "{\"title\":\"Error contract test\"}");
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<ChatSummaryResponse>())!;
        }

        public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? body = null, bool csrf = true, string contentType = "application/json")
        {
            using var request = new HttpRequestMessage(method, path);
            request.Headers.TryAddWithoutValidation("X-Request-ID", RequestId);
            if (method != HttpMethod.Get && csrf)
            {
                using var csrfResponse = await SendAsync(HttpMethod.Get, "/api/auth/csrf");
                var token = await csrfResponse.Content.ReadFromJsonAsync<CsrfTokenResponse>();
                request.Headers.Add("X-CSRF-TOKEN", token!.Token);
            }
            var cookieHeader = _cookies.GetCookieHeader(client.BaseAddress!);
            if (cookieHeader.Length > 0) request.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
            if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, contentType);
            var response = await client.SendAsync(request);
            if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
                foreach (var cookie in cookies) _cookies.SetCookies(client.BaseAddress!, cookie);
            return response;
        }

        public async ValueTask DisposeAsync()
        {
            client.Dispose();
            await app.DisposeAsync();
            Directory.Delete(directory, recursive: true);
        }
    }
}

internal sealed class EmptySamplingContextStore : ISamplingContextStore
{
    public Task SaveAsync(Guid userId, Guid chatId, StoredSamplingContext context, CancellationToken token) => Task.CompletedTask;
    public Task<StoredSamplingContext?> ReadAsync(Guid userId, Guid chatId, CancellationToken token) => Task.FromResult<StoredSamplingContext?>(null);
}

internal sealed class EmptyAuditFailureWriter : IAuditFailureWriter
{
    public Task WriteAsync(Guid? actorId, string requestId, CancellationToken token) => Task.CompletedTask;
}
