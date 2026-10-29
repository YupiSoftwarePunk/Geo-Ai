using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using doc_reader.Application.DTO.Accounts;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using Microsoft.Extensions.Logging;
using Xunit;

namespace doc_reader.Tests;

public sealed class AuthenticationSecurityTests
{
    [Theory]
    [InlineData("GET", "/api/auth/csrf")]
    [InlineData("POST", "/api/auth/login")]
    [InlineData("GET", "/api/auth/me")]
    [InlineData("POST", "/api/auth/logout")]
    public async Task RequiredHttpsRejectsHttpAuthWithoutCreatingCookiesOrSessions(string method, string path)
    {
        await using var host = await ApiErrorHttpTests.TestHost.StartAsync(requireHttps: true);
        using var request = new HttpRequestMessage(new HttpMethod(method), "http://localhost" + path);
        if (method == "POST") request.Content = JsonContent.Create(new { username = "missing", password = "HTTP_TEST_PASSWORD" });
        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("access_denied", await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.Contains("X-Request-ID"));
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.Empty(host.State.Sessions);
        Assert.Empty(host.State.AuthenticationEvents);
        using var health = await host.Client.GetAsync("http://localhost/health/live");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        using var schemaResponse = await host.Client.GetAsync("http://localhost/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, schemaResponse.StatusCode);
        var schema = System.Text.Json.Nodes.JsonNode.Parse(await schemaResponse.Content.ReadAsStringAsync())!;
        Assert.NotNull(schema["paths"]![path]![method.ToLowerInvariant()]!["responses"]!["403"]);
    }

    [Fact]
    public async Task HttpsCookiesCsrfLogoutReplayAndLogsProtectCredentials()
    {
        var logs = new CaptureLogs();
        await using var host = await ApiErrorHttpTests.TestHost.StartAsync(logProvider: logs, requireHttps: true);
        const string password = "AUTH_PASSWORD_SENTINEL_123";
        const string wrongPassword = "AUTH_WRONG_SENTINEL_123";
        var user = new AppUser { Id = host.State.UserId, Username = "review", NormalizedUsername = "REVIEW", Role = "admin" };
        user.PasswordHash = new UserPasswordHasher().Hash(user, password);
        host.State.Users.Add(user);
        using var csrfResponse = await host.SendAsync(HttpMethod.Get, "/api/auth/csrf");
        var csrf = (await csrfResponse.Content.ReadFromJsonAsync<CsrfTokenResponse>())!.Token!;
        var csrfCookie = csrfResponse.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("doc-reader.csrf="));
        Assert.Contains("secure", csrfCookie.ToLowerInvariant());
        Assert.Contains("samesite=strict", csrfCookie.ToLowerInvariant());

        using var missingCsrf = await host.SendAsync(HttpMethod.Post, "/api/auth/login",
            JsonSerializer.Serialize(new { username = "review", password }), csrf: false);
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        Assert.Empty(host.State.Sessions);

        using var wrong = await host.SendAsync(HttpMethod.Post, "/api/auth/login",
            JsonSerializer.Serialize(new { username = "review", password = wrongPassword }));
        using var unknown = await host.SendAsync(HttpMethod.Post, "/api/auth/login",
            JsonSerializer.Serialize(new { username = "unknown", password = wrongPassword }));
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(await wrong.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());

        using var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", JsonSerializer.Serialize(new { username = "review", password }));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie = login.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("doc-reader.session="));
        foreach (var flag in new[] { "secure", "httponly", "samesite=strict" }) Assert.Contains(flag, cookie.ToLowerInvariant());
        var cookieHeader = cookie.Split(';')[0];
        var sessionId = Assert.Single(host.State.Sessions).Id.ToString();
        var valueOffset = cookieHeader.IndexOf('=') + 1;
        var tamperedCookie = cookieHeader[..valueOffset] + (cookieHeader[valueOffset] == 'A' ? "B" : "A") + cookieHeader[(valueOffset + 1)..];
        using var tampered = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        tampered.Headers.Add("Cookie", tamperedCookie);
        using var tamperedResponse = await host.Client.SendAsync(tampered);
        Assert.Equal(HttpStatusCode.Unauthorized, tamperedResponse.StatusCode);
        const string invalidCsrf = "INVALID_CSRF_SENTINEL_123";
        using var forged = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        forged.Headers.Add("Cookie", cookieHeader + "; " + csrfCookie.Split(';')[0]);
        forged.Headers.Add("X-CSRF-TOKEN", invalidCsrf);
        using var forgedResponse = await host.Client.SendAsync(forged);
        Assert.Equal(HttpStatusCode.BadRequest, forgedResponse.StatusCode);
        Assert.Single(host.State.Sessions);
        const string createdPassword = "CREATED_PASSWORD_SENTINEL_123";
        using var created = await host.SendAsync(HttpMethod.Post, "/api/users",
            JsonSerializer.Serialize(new { username = "created-review", password = createdPassword, role = "user" }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var deniedLogout = await host.SendAsync(HttpMethod.Post, "/api/auth/logout", csrf: false);
        Assert.Equal(HttpStatusCode.BadRequest, deniedLogout.StatusCode);
        Assert.Single(host.State.Sessions);
        using var logout = await host.SendAsync(HttpMethod.Post, "/api/auth/logout");
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Empty(host.State.Sessions);
        using var replay = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        replay.Headers.Add("Cookie", cookieHeader);
        using var replayResponse = await host.Client.SendAsync(replay);
        Assert.Equal(HttpStatusCode.Unauthorized, replayResponse.StatusCode);

        Assert.Equal(4, host.State.AuthenticationEvents.Count);
        Assert.Equal(2, host.State.AuthenticationEvents.Count(entry => entry.Action == "authentication.login_failed"));
        Assert.Contains(host.State.AuthenticationEvents, entry => entry.Action == "authentication.login_succeeded");
        Assert.Contains(host.State.AuthenticationEvents, entry => entry.Action == "authentication.logout");
        Assert.All(host.State.AuthenticationEvents, entry => { Assert.Null(entry.Changes); Assert.NotNull(entry.RequestId); });
        Assert.All(host.State.AuthenticationEvents.Where(entry => entry.Action == "authentication.login_failed"), entry => Assert.Null(entry.ActorUserId));
        var journal = JsonSerializer.Serialize(host.State.AuthenticationEvents);
        var rendered = string.Join('\n', logs.Messages);
        Assert.Contains("Local login succeeded", rendered);
        Assert.Contains("Local login failed", rendered);
        Assert.Contains("Local logout completed", rendered);
        var secrets = new[] { password, wrongPassword, createdPassword, user.PasswordHash,
            host.State.Users.Single(item => item.Username == "created-review").PasswordHash,
            csrf, invalidCsrf, tamperedCookie.Split('=', 2)[1], cookieHeader.Split('=', 2)[1], csrfCookie.Split(';')[0].Split('=', 2)[1], sessionId };
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, rendered);
            Assert.DoesNotContain(secret, journal);
        }
    }

    [Fact]
    public async Task RateLimitedAttemptDoesNotLogPasswordOrCreateSession()
    {
        var logs = new CaptureLogs();
        await using var host = await ApiErrorHttpTests.TestHost.StartAsync(logProvider: logs,
            loginProtection: doc_reader.Application.Options.LoginProtectionOptions.Default with { RatePermitLimit = 1 });
        const string password = "RATE_LIMIT_PASSWORD_SENTINEL";
        for (var index = 0; index < 2; index++)
        {
            using var response = await host.SendAsync(HttpMethod.Post, "/api/auth/login", JsonSerializer.Serialize(new { username = "missing", password }));
            Assert.Equal(index == 0 ? HttpStatusCode.Unauthorized : HttpStatusCode.TooManyRequests, response.StatusCode);
        }
        Assert.Empty(host.State.Sessions);
        Assert.NotEmpty(logs.Messages);
        Assert.DoesNotContain(password, string.Join('\n', logs.Messages));
    }

    [Fact]
    public void CredentialRecordsHaveSafeStringRepresentationWithoutChangingJson()
    {
        const string secret = "DTO_SECRET_SENTINEL";
        var request = new LoginRequest("review", secret);
        Assert.DoesNotContain(secret, request.ToString());
        Assert.DoesNotContain(secret, new CreateUserRequest("review", secret).ToString());
        Assert.DoesNotContain(secret, new CsrfTokenResponse(secret).ToString());
        var id = Guid.NewGuid();
        Assert.DoesNotContain(id.ToString(), new doc_reader.Application.Models.AccountLogin(new UserResponse(Guid.NewGuid(), "review", "user", DateTime.UtcNow), id, DateTime.UtcNow).ToString());
        Assert.Contains(secret, JsonSerializer.Serialize(request)); // Wire contract still sends the password to the server.
        Assert.Contains(secret, JsonSerializer.Serialize(new CsrfTokenResponse(secret)));
    }

    private sealed class CaptureLogs : ILoggerProvider, ISupportExternalScope
    {
        internal ConcurrentQueue<string> Messages { get; } = new();
        private IExternalScopeProvider scopes = new LoggerExternalScopeProvider();
        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => scopes = scopeProvider;
        public ILogger CreateLogger(string categoryName) => new Sink(this);
        public void Dispose() { }
        private sealed class Sink(CaptureLogs owner) : ILogger
        {
            public bool IsEnabled(LogLevel logLevel) => true;
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => owner.scopes.Push(state);
            public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                owner.Messages.Enqueue(formatter(state, exception) + exception);
                if (state is IEnumerable<KeyValuePair<string, object?>> values)
                    foreach (var value in values) owner.Messages.Enqueue(value.Key + "=" + value.Value);
                owner.scopes.ForEachScope((scope, messages) =>
                {
                    if (scope is IEnumerable<KeyValuePair<string, object?>> pairs)
                        foreach (var pair in pairs) messages.Enqueue(pair.Key + "=" + pair.Value);
                    else messages.Enqueue(scope?.ToString() ?? "");
                }, owner.Messages);
            }
        }
    }
}
