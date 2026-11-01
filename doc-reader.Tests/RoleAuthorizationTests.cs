using System.Net;
using System.Net.Http.Json;
using doc_reader.Application.Authorization;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Accounts;
using doc_reader.Application.DTO.Errors;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using TestHost = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class RoleAuthorizationTests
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
    public void CapabilityMatrixHasNoImplicitSuperuserOrUnknownRoleAccess(string? role, bool chat, bool management, bool knowledge, bool audit)
    {
        Assert.Equal(chat, Permissions.Allows(role, Permissions.UseOwnChats));
        Assert.Equal(chat, Permissions.Allows(role, Permissions.ReadAssignedDocuments));
        Assert.Equal(chat, Permissions.Allows(role, Permissions.UseAssignedAgents));
        Assert.Equal(management, Permissions.Allows(role, Permissions.ManageUsers));
        Assert.Equal(management, Permissions.Allows(role, Permissions.ManageAgents));
        Assert.Equal(management, Permissions.Allows(role, Permissions.ManageSettings));
        Assert.Equal(knowledge, Permissions.Allows(role, Permissions.ManageAssignedKnowledge));
        Assert.Equal(audit, Permissions.Allows(role, Permissions.ReadAssignedAudit));
        Assert.False(Permissions.Allows(role, "unknown_permission"));
    }

    [Theory]
    [InlineData("user", 403, 200)]
    [InlineData("department_head", 403, 200)]
    [InlineData("knowledge_admin", 403, 200)]
    [InlineData("admin", 200, 200)]
    [InlineData("auditor", 403, 403)]
    public async Task RealSessionEnforcesRoleBoundaries(string role, int usersStatus, int chatStatus)
    {
        await using var host = await TestHost.StartAsync(failGeneration: false);
        await host.LoginAsync(role);
        using var users = await host.SendAsync(HttpMethod.Get, "/api/users");
        Assert.Equal(usersStatus, (int)users.StatusCode);
        using var chats = await host.SendAsync(HttpMethod.Get, "/api/chats");
        Assert.Equal(chatStatus, (int)chats.StatusCode);
        using var query = await host.SendAsync(HttpMethod.Post, "/query", """{"prompt":"hello","useDocuments":false}""");
        Assert.Equal(chatStatus, (int)query.StatusCode);
        if (chatStatus == 403)
        {
            var error = await query.Content.ReadFromJsonAsync<ApiErrorResponse>();
            Assert.Equal("access_denied", error!.Code);
            Assert.Equal(host.RequestId, error.RequestId);
            Assert.Equal(0, host.Generator.Calls);
        }
    }

    [Theory]
    [InlineData("user")]
    [InlineData("department_head")]
    [InlineData("knowledge_admin")]
    [InlineData("admin")]
    [InlineData("auditor")]
    public async Task SystemAdminCanCreateEverySpecificationRole(string role)
    {
        await using var host = await TestHost.StartAsync();
        await host.LoginAsync();
        using var response = await host.SendAsync(HttpMethod.Post, "/api/users",
            $$"""{"username":"new-account","password":"synthetic-password","role":"{{role}}"}""");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(role, (await response.Content.ReadFromJsonAsync<UserResponse>())!.Role);
    }

    [Theory]
    [InlineData("user")]
    [InlineData("department_head")]
    [InlineData("knowledge_admin")]
    [InlineData("auditor")]
    public async Task NonSystemRolesCannotCreateOrPromoteAccounts(string role)
    {
        await using var host = await TestHost.StartAsync();
        await host.LoginAsync(role);
        using var response = await host.SendAsync(HttpMethod.Post, "/api/users",
            """{"username":"elevated-account","password":"synthetic-password","role":"admin"}""");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Single(host.State.Users);
    }

    [Fact]
    public async Task SystemRoleDoesNotGrantOtherAccountsHistory()
    {
        await using var host = await TestHost.StartAsync();
        await host.LoginAsync();
        var other = new AppUser { Username = "other", NormalizedUsername = "OTHER" };
        var chat = new Chat { UserId = other.Id, Title = "PRIVATE_DOCUMENT_TITLE" };
        host.State.Users.Add(other);
        host.State.Chats.Add(chat);
        host.State.Messages.Add(new ChatMessage { Id = 1, ChatId = chat.Id, Content = "PRIVATE_MESSAGE_BODY", Role = ChatMessageRole.Assistant });
        foreach (var path in new[] { $"/api/users/{other.Id}/chats", $"/api/users/{other.Id}/chats/{chat.Id}/messages", $"/api/chats/{chat.Id}" })
        {
            using var response = await host.SendAsync(HttpMethod.Get, path);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.DoesNotContain(chat.Title, await response.Content.ReadAsStringAsync());
            Assert.DoesNotContain("PRIVATE_MESSAGE_BODY", await response.Content.ReadAsStringAsync());
        }
    }

    [Theory]
    [InlineData("user")]
    [InlineData("department_head")]
    [InlineData("knowledge_admin")]
    [InlineData("admin")]
    public async Task SharedDirectoryCannotBypassDocumentAssignmentsEvenForAdministrators(string role)
    {
        await using var host = await TestHost.StartAsync(failGeneration: false,
            configureServices: services => services.AddSingleton<IDocumentLibrary, FileDocumentLibrary>());
        var documentRoot = host.Services.GetRequiredService<BackendOptions>().Storage.DocumentRoot;
        await File.WriteAllTextAsync(Path.Combine(documentRoot, "private.txt"), "PRIVATE_DOCUMENT_CONTENT");
        await host.LoginAsync(role);
        var chat = await host.CreateChatAsync();
        foreach (var path in new[] { "/query", $"/api/chats/{chat.Id}/messages" })
        {
            using var response = await host.SendAsync(HttpMethod.Post, path, """{"prompt":"show documents","useDocuments":true}""");
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("access_denied", (await response.Content.ReadFromJsonAsync<ApiErrorResponse>())!.Code);
            Assert.DoesNotContain("PRIVATE_DOCUMENT_CONTENT", await response.Content.ReadAsStringAsync());
        }
        Assert.Equal(0, host.Generator.Calls);
    }

    [Fact]
    public async Task SessionWithOldRoleIsRejectedOnTheNextRequest()
    {
        await using var host = await TestHost.StartAsync();
        await host.LoginAsync();
        host.State.Users.Single().Role = "auditor";
        using var response = await host.SendAsync(HttpMethod.Get, "/api/users");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("unknown_role")]
    [InlineData("ADMIN")]
    public async Task UnknownRolesCannotBeAssignedThroughAccountCreation(string role)
    {
        await using var host = await TestHost.StartAsync();
        await host.LoginAsync();
        using var response = await host.SendAsync(HttpMethod.Post, "/api/users",
            $$"""{"username":"invalid-role","password":"synthetic-password","role":"{{role}}"}""");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Single(host.State.Users);
    }
}
