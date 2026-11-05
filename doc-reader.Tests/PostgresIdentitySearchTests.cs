using System.Net;
using System.Net.Http.Json;
using doc_reader.Api.Fixtures;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Accounts;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.Exceptions;
using doc_reader.Domain.Authorization;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresIdentitySearchTests
{
    [PostgreSqlFact]
    public async Task SearchUsesLiteralCaseInsensitiveSqlBeforePaginationAndRechecksRoles()
    {
        await using var isolated = await Database.CreateAsync();
        var password = "IDENTITY_SEARCH_TEST_PASSWORD";
        var users = SystemRoles.All.Select((role, index) => User("operator" + index, role)).ToArray();
        var admin = users.Single(user => user.Role == "admin");
        var targets = new[] { User("Alpha-one", "user"), User("aLPHa_two", "user"), User("beta", "user") };
        for (var index = 0; index < targets.Length; index++) targets[index].CreatedAtUtc = DateTime.UtcNow.AddDays(-1).AddSeconds(index);
        var groups = new[] { "Геология А", "геология Б", "Гео_логия", "Гео%логия", "Гео\\логия", "other" }
            .Select(name => new AppGroup { Name = name }).ToArray();
        await using (var db = isolated.CreateContext())
        {
            await db.Database.MigrateAsync(); db.Users.AddRange(users.Concat(targets)); db.Groups.AddRange(groups);
            db.GroupMemberships.Add(new() { GroupId = groups[0].Id, UserId = targets[0].Id }); await db.SaveChangesAsync();
        }
        foreach (var fixtures in new[] { false, true })
        {
            await using var host = await Host.StartAsync(configureServices: services =>
            {
                services.AddScoped(_ => isolated.CreateContext()); services.AddScoped<IAccountStore, EfAccountStore>();
                services.AddScoped<IIdentityCatalogStore, EfIdentityCatalogStore>(); services.AddSingleton(new ApiFixtureOptions(fixtures));
            });
            using var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", System.Text.Json.JsonSerializer.Serialize(new { username = admin.Username, password }));
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            for (var offset = 0; offset < 2; offset++)
            {
                using var response = await host.SendAsync(HttpMethod.Get, $"/api/users?search=%20aLpHa%20&limit=1&offset={offset}");
                Assert.Equal(targets[offset].Id, Assert.Single((await response.Content.ReadFromJsonAsync<UserResponse[]>())!).Id);
                Assert.Equal(offset == 0 ? "true" : "false", response.Headers.GetValues("X-Has-More").Single());
                Assert.DoesNotContain("password", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
            }
            var ordered = groups.Take(2).OrderBy(group => group.Id).ToArray();
            for (var offset = 0; offset < 2; offset++)
            {
                using var response = await host.SendAsync(HttpMethod.Get, $"/api/admin/groups?search={Uri.EscapeDataString(" ГЕОЛОГИЯ ")}&limit=1&offset={offset}");
                var group = Assert.Single((await response.Content.ReadFromJsonAsync<GroupResponse[]>())!);
                Assert.Equal(ordered[offset].Id, group.Id);
                Assert.Equal(group.Id == groups[0].Id ? new[] { targets[0].Id } : [], group.UserIds);
                Assert.Equal(offset == 0 ? "true" : "false", response.Headers.GetValues("X-Has-More").Single());
            }
            foreach (var (search, expectedGroups, expectedUsers) in new[]
            {
                ("_", 1, 1), ("%", 1, 0), ("\\", 1, 0), ("' OR TRUE --", 0, 0), ("absent", 0, 0), ("  ", groups.Length, users.Length + targets.Length)
            })
            {
                using var foundGroups = await host.SendAsync(HttpMethod.Get, "/api/admin/groups?search=" + Uri.EscapeDataString(search));
                using var foundUsers = await host.SendAsync(HttpMethod.Get, "/api/users?search=" + Uri.EscapeDataString(search));
                Assert.Equal(expectedGroups, (await foundGroups.Content.ReadFromJsonAsync<GroupResponse[]>())!.Length);
                Assert.Equal(expectedUsers, (await foundUsers.Content.ReadFromJsonAsync<UserResponse[]>())!.Length);
            }
            using var roles = await host.SendAsync(HttpMethod.Get, "/api/admin/roles");
            Assert.Equal(5, (await roles.Content.ReadFromJsonAsync<RoleResponse[]>())!.Length);
        }
        await using (var db = isolated.CreateContext())
        {
            foreach (var user in users.Where(user => user.Role != "admin"))
            {
                await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new EfAccountStore(db).ListAsync(user.Id, 0, 10, "alpha", default));
                await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new EfIdentityCatalogStore(db).ListGroupsAsync(user.Id, 0, 10, default, "геология"));
            }
            await db.Users.Where(user => user.Id == admin.Id).ExecuteUpdateAsync(setters => setters.SetProperty(user => user.Role, "user"));
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new EfAccountStore(db).ListAsync(admin.Id, 0, 10, null, default));
            Assert.False(await db.AuditEvents.AnyAsync(entry => entry.Action == "group.updated" || entry.Action == "user.role_changed"));
        }
        AppUser User(string name, string role)
        {
            var user = new AppUser { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role };
            user.PasswordHash = new UserPasswordHasher().Hash(user, password); return user;
        }
    }
}
