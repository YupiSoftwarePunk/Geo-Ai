using System.Reflection;
using System.Security.Claims;
using doc_reader.Api.Authentication;
using doc_reader.Application.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace doc_reader.Tests;

public sealed class AuthorizationPolicyTests
{
    [Theory]
    [InlineData("user", true, false, false, false)]
    [InlineData("department_head", true, false, false, false)]
    [InlineData("knowledge_admin", true, false, true, false)]
    [InlineData("admin", true, true, true, true)]
    [InlineData("auditor", false, false, false, true)]
    [InlineData("unknown_role", false, false, false, false)]
    [InlineData("ADMIN", false, false, false, false)]
    [InlineData(null, false, false, false, false)]
    public async Task Http_policies_enforce_the_agreed_capability_matrix(string? role, bool personal, bool administration, bool knowledge, bool audit)
    {
        using var services = Services();
        var authorization = services.GetRequiredService<IAuthorizationService>();
        var principal = Principal(role, authenticated: true);
        foreach (var (permission, expected) in new[]
        {
            (Permissions.UseOwnChats, personal),
            (Permissions.UseAssignedAgents, personal),
            (Permissions.ReadAssignedDocuments, personal),
            (Permissions.ManageUsers, administration),
            (Permissions.ManageAgents, administration),
            (Permissions.ManageSettings, administration),
            (Permissions.ManageAssignedKnowledge, knowledge),
            (Permissions.ReadAssignedAudit, audit)
        })
        {
            var result = await authorization.AuthorizeAsync(principal, resource: null, permission);
            Assert.True(result.Succeeded == expected, $"Role {role ?? "<missing>"}, permission {permission}.");
        }
    }

    [Fact]
    public async Task Every_declared_capability_requires_authentication_even_with_an_administrator_role_claim()
    {
        using var services = Services();
        var provider = services.GetRequiredService<IAuthorizationPolicyProvider>();
        var authorization = services.GetRequiredService<IAuthorizationService>();
        var anonymous = Principal("admin", authenticated: false);
        // Discover constants so future capabilities cannot silently lack HTTP policy registration.
        var permissions = typeof(Permissions).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!).ToArray();
        Assert.NotEmpty(permissions);
        foreach (var permission in permissions)
        {
            var policy = await provider.GetPolicyAsync(permission);
            Assert.NotNull(policy);
            Assert.Contains(policy.Requirements, requirement => requirement is DenyAnonymousAuthorizationRequirement);
            Assert.False((await authorization.AuthorizeAsync(anonymous, resource: null, permission)).Succeeded, permission);
        }
        Assert.Null(await provider.GetPolicyAsync("unknown_permission"));
        var fallback = await provider.GetFallbackPolicyAsync();
        Assert.NotNull(fallback);
        Assert.False((await authorization.AuthorizeAsync(anonymous, resource: null, fallback)).Succeeded);
    }

    private static ClaimsPrincipal Principal(string? role, bool authenticated) => new(new ClaimsIdentity(
        role is null ? [] : new[] { new Claim(ClaimTypes.Role, role) }, authenticated ? "policy-test" : null));

    private static ServiceProvider Services()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBackendAuthorization();
        return services.BuildServiceProvider();
    }
}
