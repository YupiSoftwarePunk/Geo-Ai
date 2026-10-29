using doc_reader.Application.Options;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresLoginProtectionTests
{
    [PostgreSqlFact]
    public async Task ConcurrentFailuresAreNotLostAndThresholdBlocksCorrectPassword()
    {
        await using var database = await Database.CreateAsync();
        await SeedAsync(database);
        await using var stale = database.CreateContext();
        Assert.Equal(0, (await stale.Users.SingleAsync()).FailedLoginAttempts);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ =>
        {
            await using var context = database.CreateContext();
            Assert.Null(await Service(context).LoginAsync("test", "incorrect-password", timeout.Token));
        }));
        await using var check = database.CreateContext();
        Assert.Equal(10, (await check.Users.SingleAsync()).FailedLoginAttempts);
        // A preloaded account (e.g. cookie validation) must not overwrite the ten committed failures.
        Assert.Null(await Service(stale).LoginAsync("test", "incorrect-password", timeout.Token));
        await using var locked = database.CreateContext();
        var user = await locked.Users.SingleAsync();
        Assert.Equal(0, user.FailedLoginAttempts);
        Assert.True(user.LockoutEndUtc > DateTime.UtcNow);
        Assert.Null(await Service(locked).LoginAsync("test", "synthetic-login-password", timeout.Token));
        Assert.Empty(await locked.AuthSessions.ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task ConcurrentSuccessAndFailureHaveAWholeSerializableOutcome()
    {
        await using var database = await Database.CreateAsync();
        await SeedAsync(database);
        async Task<bool> Login(string password)
        {
            await using var context = database.CreateContext();
            return await Service(context).LoginAsync("test", password, default) is not null;
        }
        var success = Login("synthetic-login-password");
        var failure = Login("incorrect-password");
        await Task.WhenAll(success, failure);
        Assert.True(await success);
        Assert.False(await failure);
        await using var check = database.CreateContext();
        Assert.InRange((await check.Users.SingleAsync()).FailedLoginAttempts, 0, 1);
        Assert.Single(await check.AuthSessions.ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task FailedPersistenceRollsBackCounterLockoutRehashAndSession()
    {
        foreach (var correctPassword in new[] { false, true })
        {
            await using var database = await Database.CreateAsync();
            var originalHash = await SeedAsync(database, failures: 10, legacyHash: true);
            await using var context = new ChatDbContext(new DbContextOptionsBuilder<ChatDbContext>()
                .UseNpgsql(database.ConnectionString).AddInterceptors(new RejectSave()).Options);
            await Assert.ThrowsAsync<InvalidOperationException>(() => Service(context).LoginAsync("test",
                correctPassword ? "synthetic-login-password" : "incorrect-password", default));
            await using var check = database.CreateContext();
            var user = await check.Users.SingleAsync();
            Assert.Equal(10, user.FailedLoginAttempts);
            Assert.Null(user.LockoutEndUtc);
            Assert.Equal(originalHash, user.PasswordHash);
            Assert.Empty(await check.AuthSessions.ToArrayAsync());
        }
    }

    private static AccountService Service(ChatDbContext context) => new(new EfAccountStore(context), null!, new UserPasswordHasher(),
        null!, PaginationOptions.Default, null!, SessionLifetimeOptions.Default, TimeProvider.System,
        LoginProtectionOptions.Default with { MaxFailedAttempts = 11 });

    private static async Task<string> SeedAsync(Database database, int failures = 0, bool legacyHash = false)
    {
        await using var context = database.CreateContext();
        await context.Database.MigrateAsync();
        var user = new AppUser { Username = "test", NormalizedUsername = "TEST", Role = "user", FailedLoginAttempts = failures };
        user.PasswordHash = legacyHash
            ? new PasswordHasher<AppUser>(Options.Create(new PasswordHasherOptions { IterationCount = 10000 })).HashPassword(user, "synthetic-login-password")
            : new UserPasswordHasher().Hash(user, "synthetic-login-password");
        if (legacyHash) Assert.Equal(doc_reader.Application.Models.PasswordCheckResult.RehashNeeded,
            new UserPasswordHasher().Verify(user, "synthetic-login-password"));
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user.PasswordHash;
    }

    private sealed class RejectSave : SaveChangesInterceptor
    {
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Synthetic persistence rejection.");
    }
}
