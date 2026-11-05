using System.Net;
using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Application.Options;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Configuration;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace doc_reader.Tests;

public sealed class LoginProtectionTests
{
    [Fact]
    public async Task UnknownLockedAndUnknownRoleUseDummyVerificationAndNeverCreateSession()
    {
        var state = new ApplicationServicesTests.State();
        var hasher = new CountingHasher();
        var clock = new Clock();
        var service = Service(state, hasher, clock);
        Assert.Null(await service.LoginAsync("missing", "incorrect", default));
        await service.CreateAsync("test", "synthetic-password", "user", "account-test", default);
        var user = Assert.Single(state.Users);
        user.LockoutEndUtc = clock.Now.AddMinutes(1).UtcDateTime;
        Assert.Null(await service.LoginAsync("test", "synthetic-password", default));
        user.LockoutEndUtc = null;
        user.Role = "unknown";
        Assert.Null(await service.LoginAsync("test", "synthetic-password", default));
        Assert.Equal(3, hasher.DummyChecks);
        Assert.Equal(0, hasher.UserChecks);
        Assert.Empty(state.Sessions);
    }

    [Fact]
    public async Task ConfiguredThresholdAndDurationUnlockAtBoundaryAndSuccessResetsCounter()
    {
        var state = new ApplicationServicesTests.State();
        var clock = new Clock();
        var service = Service(state, new UserPasswordHasher(), clock);
        await service.CreateAsync("test", "synthetic-password", "user", "account-test", default);
        Assert.Null(await service.LoginAsync("test", "incorrect", default));
        Assert.Equal(1, state.Users.Single().FailedLoginAttempts);
        Assert.NotNull(await service.LoginAsync("test", "synthetic-password", default));
        Assert.Equal(0, state.Users.Single().FailedLoginAttempts);
        for (var i = 0; i < 3; i++) Assert.Null(await service.LoginAsync("test", "incorrect", default));
        Assert.Equal(clock.Now.AddSeconds(30).UtcDateTime, state.Users.Single().LockoutEndUtc);
        Assert.Null(await service.LoginAsync("test", "synthetic-password", default));
        clock.Now = clock.Now.AddSeconds(30);
        Assert.NotNull(await service.LoginAsync("test", "synthetic-password", default));
        Assert.Null(state.Users.Single().LockoutEndUtc);
        Assert.Equal(0, state.Users.Single().FailedLoginAttempts);
    }

    [Fact]
    public async Task HttpFailuresAreIdenticalAndConfiguredIpLimiterReturns429()
    {
        await using var host = await ApiErrorHttpTests.TestHost.StartAsync(loginProtection:
            LoginProtectionOptions.Default with { RatePermitLimit = 3 });
        await host.LoginAsync(); // First request consumes one permit.
        using var wrong = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"admin","password":"incorrect-password"}""");
        using var missing = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"missing","password":"incorrect-password"}""");
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Equal(await wrong.Content.ReadAsStringAsync(), await missing.Content.ReadAsStringAsync());
        using var limited = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"admin","password":"incorrect-password"}""");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Contains("rate_limit_exceeded", await limited.Content.ReadAsStringAsync());
        Assert.Single(host.State.Sessions);
    }

    [Fact]
    public void ExplicitConfigurationIsReadAndDefaultsArePreserved()
    {
        Assert.Equal(LoginProtectionOptions.Default, Read(new()).LoginProtection);
        var options = Read(new() { ["AUTH_MAX_FAILED_ATTEMPTS"] = "3", ["AUTH_LOCKOUT_SECONDS"] = "30", ["AUTH_LOGIN_RATE_LIMIT"] = "7", ["AUTH_LOGIN_RATE_WINDOW_SECONDS"] = "10" });
        Assert.Equal(new LoginProtectionOptions(3, TimeSpan.FromSeconds(30), 7, TimeSpan.FromSeconds(10)), options.LoginProtection);
    }

    [Theory]
    [InlineData("AUTH_MAX_FAILED_ATTEMPTS", "0")]
    [InlineData("AUTH_LOCKOUT_SECONDS", "-1")]
    [InlineData("AUTH_LOGIN_RATE_LIMIT", "")]
    [InlineData("AUTH_LOGIN_RATE_WINDOW_SECONDS", "2147483647")]
    [InlineData("AUTH_MAX_FAILED_ATTEMPTS", "SYNTHETIC_SECRET")]
    public void InvalidConfigurationIsRejectedWithoutDisclosingValues(string key, string value)
    {
        var error = Assert.Throws<ApplicationConfigurationException>(() => Read(new() { [key] = value }));
        Assert.Contains(key, error.Message);
        Assert.DoesNotContain("SYNTHETIC_SECRET", error.Message);
    }

    private static BackendOptions Read(Dictionary<string, string?> settings) => BackendOptions.Read(
        new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), Path.GetTempPath());
    private static AccountService Service(ApplicationServicesTests.State state, IUserPasswordHasher hasher, TimeProvider clock) =>
        new(state, state, hasher, state, PaginationOptions.Default, new ApplicationServicesTests.FakeDocuments(),
            SessionLifetimeOptions.Default, clock, new(3, TimeSpan.FromSeconds(30), 20, TimeSpan.FromMinutes(1)));

    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class CountingHasher : IUserPasswordHasher
    {
        private readonly UserPasswordHasher inner = new();
        internal int DummyChecks, UserChecks;
        public string Hash(AppUser user, string password) => inner.Hash(user, password);
        public PasswordCheckResult Verify(AppUser user, string password) { UserChecks++; return inner.Verify(user, password); }
        public void VerifyDummy(string password) { DummyChecks++; inner.VerifyDummy(password); }
    }
}
