using System.Net;
using doc_reader.Application.Options;
using doc_reader.Application.Services;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace doc_reader.Tests;

public sealed class SessionLifetimeTests
{
    [Fact]
    public void DefaultPreservesExistingEightHoursAndExplicitValueIsRead()
    {
        var empty = new ConfigurationBuilder().Build();
        Assert.Equal(TimeSpan.FromHours(8), BackendOptions.Read(empty, Path.GetTempPath()).Sessions.Lifetime);
        Assert.Equal(TimeSpan.FromSeconds(90), Read("90").Sessions.Lifetime);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("")]
    [InlineData("2147483648")]
    [InlineData("SYNTHETIC_SECRET_VALUE")]
    public void InvalidLifetimeFailsWithoutPrintingConfigurationValue(string value)
    {
        var error = Assert.Throws<ApplicationConfigurationException>(() => Read(value));
        Assert.Contains("AUTH_SESSION_LIFETIME_SECONDS", error.Message);
        Assert.DoesNotContain("SYNTHETIC_SECRET_VALUE", error.Message);
        if (value.Length > 10) Assert.DoesNotContain(value, error.Message);
    }

    [Fact]
    public async Task StoredSessionExpiresAtBoundaryAndLogoutImmediatelyRevokesIt()
    {
        var state = new ApplicationServicesTests.State();
        var clock = new MutableClock();
        var service = new AccountService(state, state, new UserPasswordHasher(), state, PaginationOptions.Default,
            new ApplicationServicesTests.FakeDocuments(), new(TimeSpan.FromSeconds(90)), clock, LoginProtectionOptions.Default);
        await service.CreateAsync("test", "synthetic-test-password", "user", "account-test", default);
        var login = (await service.LoginAsync("test", "synthetic-test-password", default))!;
        var session = Assert.Single(state.Sessions);
        Assert.Equal(login.ExpiresAtUtc, session.ExpiresAtUtc);
        Assert.Equal(clock.Now.AddSeconds(90).UtcDateTime, login.ExpiresAtUtc);
        clock.Now = clock.Now.AddSeconds(89);
        Assert.True(await service.ValidateSessionAsync(login.User.Id, login.SessionId, "user", default));
        clock.Now = clock.Now.AddSeconds(1);
        Assert.False(await service.ValidateSessionAsync(login.User.Id, login.SessionId, "user", default));
        var next = (await service.LoginAsync("test", "synthetic-test-password", default))!;
        state.SessionId = next.SessionId;
        await service.LogoutAsync(default);
        Assert.False(await service.ValidateSessionAsync(next.User.Id, next.SessionId, "user", default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CookieAndDatabaseUseSameLifetimeAndEitherExpiryClosesApi(bool expireStoredSession)
    {
        var clock = new MutableClock();
        var lifetime = new SessionLifetimeOptions(TimeSpan.FromSeconds(90));
        await using var host = await ApiErrorHttpTests.TestHost.StartAsync(sessionLifetime: lifetime, configureServices: services =>
        {
            services.AddSingleton<TimeProvider>(clock);
        });
        await host.LoginAsync();
        var cookie = host.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);
        Assert.Equal(lifetime.Lifetime, cookie.ExpireTimeSpan);
        Assert.Same(clock, cookie.TimeProvider);
        Assert.False(cookie.SlidingExpiration);
        Assert.Equal(clock.Now.AddSeconds(90).UtcDateTime, Assert.Single(host.State.Sessions).ExpiresAtUtc);
        using var before = await host.SendAsync(HttpMethod.Get, "/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        if (expireStoredSession) host.State.Sessions.Single().ExpiresAtUtc = clock.Now.UtcDateTime;
        else clock.Now = clock.Now.AddSeconds(91);
        using var after = await host.SendAsync(HttpMethod.Get, "/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    private static BackendOptions Read(string value) => BackendOptions.Read(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["AUTH_SESSION_LIFETIME_SECONDS"] = value }).Build(), Path.GetTempPath());

    private sealed class MutableClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
