using System.Security.Claims;
using doc_reader.Application.Authorization;
using Microsoft.AspNetCore.Authorization;

namespace doc_reader.Api.Authentication;

public static class AuthorizationConfiguration
{
    public static IServiceCollection AddBackendAuthorization(this IServiceCollection services)
    {
        services.AddAuthorization(options =>
        {
            options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
            foreach (var permission in new[] { Permissions.UseOwnChats, Permissions.ManageUsers, Permissions.UseAssignedAgents,
                Permissions.ReadAssignedDocuments, Permissions.ManageAgents, Permissions.ManageSettings,
                Permissions.ManageAssignedKnowledge, Permissions.ReadAssignedAudit })
                options.AddPolicy(permission, policy => policy.RequireAuthenticatedUser().RequireAssertion(context =>
                    Permissions.Allows(context.User.FindFirstValue(ClaimTypes.Role), permission)));
        });
        return services;
    }
}
