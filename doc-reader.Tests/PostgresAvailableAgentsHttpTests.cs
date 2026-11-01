using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Agents;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using TestHost = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresAvailableAgentsHttpTests
{
    [PostgreSqlFact] public Task UserAssignedAgents() => VerifyAsync("user");
    [PostgreSqlFact] public Task HeadDepartmentAgents() => VerifyAsync("department_head");
    [PostgreSqlFact] public Task KnowledgeAdminAssignedAgents() => VerifyAsync("knowledge_admin");
    [PostgreSqlFact] public Task SystemAdminHasNoImplicitAgentOrDocumentAccess() => VerifyAsync("admin");
    [PostgreSqlFact] public Task AuditorCannotUseAssignedAgents() => VerifyAsync("auditor");

    private static async Task VerifyAsync(string role)
    {
        await using var isolated = await Database.CreateAsync();
        var actor = User("reader", role);
        var publisher = User("publisher", "admin");
        var firstGroup = new AppGroup { Name = "first" };
        var secondGroup = new AppGroup { Name = "second" };
        var department = new Department { Name = "assigned department" };
        var source = new KnowledgeSource { Name = "PRIVATE_SOURCE_NAME", UpdatedByUserId = publisher.Id };
        var document = new Document
        {
            OwnerId = publisher.Id,
            RelativePath = "PRIVATE_AGENT_DOCUMENT.txt",
            ContentHash = new string('a', 64),
            KnowledgeSources = [new() { KnowledgeSourceId = source.Id }]
        };
        await using (var database = isolated.CreateContext())
        {
            await database.Database.MigrateAsync();
            database.Users.AddRange(actor, publisher);
            database.Groups.AddRange(firstGroup, secondGroup);
            database.GroupMemberships.AddRange(new() { GroupId = firstGroup.Id, UserId = actor.Id }, new() { GroupId = secondGroup.Id, UserId = actor.Id });
            database.Departments.Add(department);
            database.UserDepartments.Add(new() { UserId = actor.Id, DepartmentId = department.Id });
            database.KnowledgeSources.Add(source);
            database.Documents.Add(document);
            await database.SaveChangesAsync();
        }
        async Task<AgentVersion> Save(Guid? id, Guid[] users, Guid[] groups, AgentStatus status = AgentStatus.Active, string name = "public agent")
        {
            await using var database = isolated.CreateContext();
            return await new AgentConfigurationService(new EfAgentConfigurationStore(database)).SaveAsync(publisher.Id, id,
                PostgresAgentConfigurationTests.Request(users, groups, [source.Id]) with { Status = status, Name = name }, "available-agents-test", default);
        }
        var agents = new List<AgentVersion>();
        for (var index = 0; index < 5; index++) agents.Add(await Save(null, [], []));
        var ordered = agents.OrderBy(version => version.AgentId.ToString(), StringComparer.Ordinal).ToArray();
        var direct = await Save(ordered[1].AgentId, [actor.Id], [], name: "public latest");
        var grouped = await Save(ordered[3].AgentId, [], [firstGroup.Id, secondGroup.Id]);
        var draft = await Save(ordered[2].AgentId, [actor.Id], [], AgentStatus.Draft);
        var disabled = await Save(ordered[4].AgentId, [actor.Id], [], AgentStatus.Disabled);
        if (role == "department_head") await Save(ordered[0].AgentId, [actor.Id], []); // A direct ACL cannot bypass a missing department scope.
        await using (var database = isolated.CreateContext())
        {
            database.DepartmentSharedAgents.Add(new() { AgentId = direct.AgentId });
            database.AgentDepartments.Add(new() { AgentId = grouped.AgentId, DepartmentId = department.Id });
            await database.SaveChangesAsync();
        }
        await using var host = await TestHost.StartAsync(configureServices: services =>
        {
            services.AddScoped(_ => isolated.CreateContext());
            services.AddScoped<IAccountStore, EfAccountStore>();
            services.AddScoped<IAgentConfigurationStore, EfAgentConfigurationStore>();
            services.AddScoped<IAgentChatStore, EfAgentChatStore>();
            services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>();
        });
        using var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"reader","password":"AGENT_HTTP_TEST_PASSWORD"}""");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        if (role == "auditor")
        {
            using var list = await host.SendAsync(HttpMethod.Get, "/api/agents");
            Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
            await UnavailableAsync(host, direct.AgentId, 403);
            await using var database = isolated.CreateContext();
            Assert.Empty(await database.Chats.ToArrayAsync());
            Assert.Equal(0, host.Generator.Calls);
            return;
        }
        var schema = JsonNode.Parse(await host.Client.GetStringAsync("/openapi/v1.json"))!;
        foreach (var (version, offset) in new[] { (direct, 0), (grouped, 1) })
        {
            using var page = await host.SendAsync(HttpMethod.Get, $"/api/agents?limit=1&offset={offset}");
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            var row = Assert.Single((await page.Content.ReadFromJsonAsync<AgentResponse[]>())!);
            Assert.Equal(version.AgentId, row.Id);
            Assert.Equal(AgentStatus.Active, row.Status);
            Assert.Equal(offset == 0 ? "true" : "false", page.Headers.GetValues("X-Has-More").Single());
            if (offset == 0) Assert.Equal("1", page.Headers.GetValues("X-Next-Offset").Single());
            var body = await page.Content.ReadAsStringAsync();
            foreach (var secret in new[] { "FIRST_PRIVATE_INSTRUCTIONS", "configured-model", "calculator", source.Id.ToString(), "PRIVATE_SOURCE_NAME" }) Assert.DoesNotContain(secret, body);
            HttpContractSchema.AssertValid(HttpContractSchema.BuildSchema(schema,
                schema["paths"]!["/api/agents"]!["get"]!["responses"]!["200"]!["content"]!["application/json"]!["schema"]!), JsonNode.Parse(body));
        }
        using (var detail = await host.SendAsync(HttpMethod.Get, $"/api/agents/{direct.AgentId}"))
        {
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
            var body = JsonNode.Parse(await detail.Content.ReadAsStringAsync())!.AsObject();
            Assert.Equal(new[] { "id", "name", "description", "status" }, body.Select(property => property.Key));
            Assert.Equal("public latest", body["name"]!.GetValue<string>());
        }
        foreach (var id in new[] { ordered[0].AgentId, draft.AgentId, disabled.AgentId, Guid.NewGuid() }) await UnavailableAsync(host, id, 404);
        await using (var database = isolated.CreateContext()) Assert.Empty(await database.Chats.ToArrayAsync());
        using (var privateDocument = await host.SendAsync(HttpMethod.Get, $"/api/documents/{document.Id}")) Assert.Equal(HttpStatusCode.NotFound, privateDocument.StatusCode);
        using (var privateDownload = await host.SendAsync(HttpMethod.Get, $"/api/documents/{document.Id}/download")) Assert.Equal(HttpStatusCode.NotFound, privateDownload.StatusCode);

        var firstChat = await CreateAsync(host, direct.AgentId, publisher.Id, ordered[1].Id);
        await CreateAsync(host, grouped.AgentId, publisher.Id, ordered[3].Id);
        var nextVersion = await Save(direct.AgentId, [actor.Id], [], name: "next public version");
        var nextChat = await CreateAsync(host, direct.AgentId, publisher.Id, direct.Id);
        await using (var database = isolated.CreateContext())
        {
            var rows = await database.Chats.AsNoTracking().ToArrayAsync();
            Assert.Equal(3, rows.Length);
            Assert.All(rows, chat => Assert.Equal(actor.Id, chat.UserId));
            Assert.Equal(direct.Id, rows.Single(chat => chat.Id == firstChat.Id).AgentVersionId);
            Assert.Equal(nextVersion.Id, rows.Single(chat => chat.Id == nextChat.Id).AgentVersionId);
        }
        if (role == "department_head")
        {
            await using var database = isolated.CreateContext();
            await database.UserDepartments.Where(member => member.UserId == actor.Id).ExecuteDeleteAsync();
            await UnavailableAsync(host, grouped.AgentId, 404);
            using var shared = await host.SendAsync(HttpMethod.Get, $"/api/agents/{direct.AgentId}");
            Assert.Equal(HttpStatusCode.OK, shared.StatusCode);
            database.UserDepartments.Add(new() { UserId = actor.Id, DepartmentId = department.Id });
            await database.SaveChangesAsync();
        }
        await using (var database = isolated.CreateContext()) await database.GroupMemberships.Where(member => member.GroupId == firstGroup.Id).ExecuteDeleteAsync();
        using (var stillAssigned = await host.SendAsync(HttpMethod.Get, $"/api/agents/{grouped.AgentId}")) Assert.Equal(HttpStatusCode.OK, stillAssigned.StatusCode);
        await using (var database = isolated.CreateContext()) await database.GroupMemberships.Where(member => member.GroupId == secondGroup.Id).ExecuteDeleteAsync();
        await UnavailableAsync(host, grouped.AgentId, 404);
        await Save(direct.AgentId, [], []);
        await UnavailableAsync(host, direct.AgentId, 404);
        using var empty = await host.SendAsync(HttpMethod.Get, "/api/agents");
        Assert.Empty((await empty.Content.ReadFromJsonAsync<AgentResponse[]>())!);
        await using (var database = isolated.CreateContext()) Assert.Equal(3, await database.Chats.CountAsync());
        Assert.Equal(0, host.Generator.Calls);
    }

    private static async Task<AgentChatResponse> CreateAsync(TestHost host, Guid agentId, Guid forgedOwner, Guid forgedVersion)
    {
        using var response = await host.SendAsync(HttpMethod.Post, "/api/agent-chats",
            $$"""{"agentId":"{{agentId}}","title":"  chosen   agent  ","userId":"{{forgedOwner}}","agentVersionId":"{{forgedVersion}}"}""");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var chat = (await response.Content.ReadFromJsonAsync<AgentChatResponse>())!;
        Assert.Equal(agentId, chat.AgentId);
        Assert.Equal("chosen agent", chat.Title);
        Assert.EndsWith($"/api/agent-chats/{chat.Id}", response.Headers.Location!.OriginalString);
        return chat;
    }
    private static async Task UnavailableAsync(TestHost host, Guid id, int status)
    {
        using var detail = await host.SendAsync(HttpMethod.Get, $"/api/agents/{id}");
        Assert.Equal(status, (int)detail.StatusCode);
        using var create = await host.SendAsync(HttpMethod.Post, "/api/agent-chats", $$"""{"agentId":"{{id}}"}""");
        Assert.Equal(status, (int)create.StatusCode);
        foreach (var response in new[] { detail, create })
        {
            var error = (await response.Content.ReadFromJsonAsync<ApiErrorResponse>())!;
            Assert.Equal(status == 403 ? "access_denied" : "not_found", error.Code);
            Assert.Equal(host.RequestId, error.RequestId);
        }
    }
    private static AppUser User(string name, string role)
    {
        var user = new AppUser { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role };
        user.PasswordHash = new UserPasswordHasher().Hash(user, "AGENT_HTTP_TEST_PASSWORD");
        return user;
    }
}
