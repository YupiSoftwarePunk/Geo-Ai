using System.Net;
using System.Net.Http.Json;
using doc_reader.Application.DTO.Accounts;
using doc_reader.Application.Options;
using doc_reader.Domain.Entities;
using Xunit;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class IdentitySearchHttpTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("user")]
    [InlineData("department_head")]
    [InlineData("knowledge_admin")]
    [InlineData("auditor")]
    public async Task SearchDoesNotBypassAdministrativePolicy(string? role)
    {
        await using var host = await Host.StartAsync();
        if (role is not null) await host.LoginAsync(role);
        foreach (var path in new[] { "/api/users?search=admin", "/api/admin/groups?search=%25" })
        {
            using var response = await host.SendAsync(HttpMethod.Get, path);
            Assert.Equal(role is null ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task UserSearchNormalizesBeforePaginationAndPreservesResponseShape()
    {
        await using var host = await Host.StartAsync(pagination: new PaginationOptions(1, 3));
        await host.LoginAsync();
        var stamp = new DateTime(2026, 11, 5, 0, 0, 0, DateTimeKind.Utc);
        host.State.Users.AddRange(new[] { "Alpha-one", "aLPHa_two", "beta" }.Select((name, index) => new AppUser
        {
            Username = name,
            NormalizedUsername = name.ToUpperInvariant(),
            Role = "user",
            CreatedAtUtc = stamp.AddSeconds(index),
            PasswordHash = "PRIVATE_HASH"
        }));
        for (var offset = 0; offset < 2; offset++)
        {
            using var response = await host.SendAsync(HttpMethod.Get, $"/api/users?search=%20aLpHa%20&limit=1&offset={offset}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var row = Assert.Single((await response.Content.ReadFromJsonAsync<UserResponse[]>())!);
            Assert.Equal(offset == 0 ? "Alpha-one" : "aLPHa_two", row.Username);
            Assert.Equal(offset == 0 ? "true" : "false", response.Headers.GetValues("X-Has-More").Single());
            Assert.DoesNotContain("PRIVATE_HASH", await response.Content.ReadAsStringAsync());
        }
        using var invalid = await host.SendAsync(HttpMethod.Get, "/api/users?search=alpha&limit=4");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Theory]
    [InlineData("/api/users")]
    [InlineData("/api/admin/groups")]
    public async Task SearchRejectsNullCharacterBeforeDatabaseExecution(string path)
    {
        await using var host = await Host.StartAsync(); await host.LoginAsync();
        using var response = await host.SendAsync(HttpMethod.Get, path + "?search=private%00value");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain("private", await response.Content.ReadAsStringAsync());
    }
}
