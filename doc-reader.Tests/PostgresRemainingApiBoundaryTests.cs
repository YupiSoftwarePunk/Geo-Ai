using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using doc_reader.Api.Fixtures;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresRemainingApiBoundaryTests
{
    [PostgreSqlFact] public Task UserBoundaries() => VerifyAsync("user");
    [PostgreSqlFact] public Task HeadBoundaries() => VerifyAsync("department_head");
    [PostgreSqlFact] public Task KnowledgeAdminBoundaries() => VerifyAsync("knowledge_admin");
    [PostgreSqlFact] public Task AdministratorBoundaries() => VerifyAsync("admin");
    [PostgreSqlFact] public Task AuditorBoundaries() => VerifyAsync("auditor");

    private static async Task VerifyAsync(string role)
    {
        await using var isolated = await Database.CreateAsync();
        var actor = User("actor", role); var administrator = User("publisher", "admin");
        var group = new AppGroup { Name = "PRIVATE_GROUP_MARKER" };
        var department = new Department { Name = "PRIVATE_DEPARTMENT_MARKER" };
        var document = new Document { OwnerId = administrator.Id, RelativePath = "PRIVATE_DOCUMENT_MARKER.txt", ContentHash = new string('a', 64) };
        await using (var database = isolated.CreateContext())
        {
            await database.Database.MigrateAsync();
            database.Users.AddRange(actor, administrator);
            database.Groups.Add(group); database.Departments.Add(department); database.Documents.Add(document);
            await database.SaveChangesAsync();
            var source = await new KnowledgeSourceService(new EfKnowledgeSourceStore(database)).SaveAsync(administrator.Id, null,
                "PRIVATE_SOURCE_MARKER", "", true, [], [], "seed-source", default);
            await new AgentConfigurationService(new EfAgentConfigurationStore(database)).SaveAsync(administrator.Id, null,
                PostgresAgentConfigurationTests.Request([], [], [source.Id]) with { SystemInstructions = "PRIVATE_AGENT_MARKER" }, "seed-agent", default);
        }
        var before = await Snapshot(isolated);
        foreach (var enabled in new[] { false, true })
        {
            await using var host = await Host.StartAsync(configureServices: services =>
            {
                services.AddScoped(_ => isolated.CreateContext());
                services.AddScoped<IAccountStore, EfAccountStore>();
                services.AddScoped<IChatStore, EfChatStore>();
                services.AddScoped<IAgentConfigurationStore, EfAgentConfigurationStore>();
                services.AddScoped<IKnowledgeSourceStore, EfKnowledgeSourceStore>(); services.AddScoped<IAuditStore, EfAuditStore>();
                services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>();
                services.AddScoped<IDocumentLibrary, FileDocumentLibrary>();
                services.AddSingleton(new ApiFixtureOptions(enabled));
            });
            using (var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"actor","password":"REMAINING_API_TEST_PASSWORD"}"""))
                Assert.Equal(HttpStatusCode.OK, login.StatusCode);

            // Admin may configure another resource, but an ID belonging to a different kind is not that resource.
            // Other roles target existing resources and attempt to spoof the actor in JSON.
            var targetUser = role == "admin" ? document.Id : administrator.Id;
            var targetGroup = role == "admin" ? document.Id : group.Id;
            var targetDocument = role == "admin" ? group.Id : document.Id;
            var acl = JsonSerializer.Serialize(new { access = new { userIds = new[] { actor.Id }, groupIds = Array.Empty<Guid>() }, actorId = administrator.Id });
            var commands = new (HttpMethod Method, string Path, string? Body)[]
            {
                (HttpMethod.Put, $"/api/admin/users/{targetUser}/role", JsonSerializer.Serialize(new { roleId = "admin", actorId = administrator.Id })),
                (HttpMethod.Put, $"/api/admin/groups/{targetGroup}/members", JsonSerializer.Serialize(new { userIds = new[] { actor.Id }, actorId = administrator.Id })),
                (HttpMethod.Put, $"/api/admin/documents/{targetDocument}/access", acl),
                (HttpMethod.Put, $"/api/admin/agents/{document.Id}/access", acl),
                (HttpMethod.Put, $"/api/admin/knowledge-sources/{document.Id}/access", acl),
                (HttpMethod.Put, $"/api/admin/audit-events/{document.Id}/access", acl),
                (HttpMethod.Get, $"/api/admin/users/{targetUser}/departments", null),
                (HttpMethod.Put, $"/api/admin/users/{targetUser}/departments", """{"departmentIds":[]}"""),
                (HttpMethod.Get, $"/api/admin/agents/{document.Id}/departments", null),
                (HttpMethod.Get, $"/api/admin/knowledge-sources/{document.Id}/departments", null),
                (HttpMethod.Get, $"/api/admin/documents/{targetDocument}/departments", null),
                (HttpMethod.Put, $"/api/admin/agents/{document.Id}/departments", """{"isSharedAcrossDepartments":true,"departmentIds":[]}"""),
                (HttpMethod.Put, $"/api/admin/knowledge-sources/{document.Id}/departments", """{"isSharedAcrossDepartments":true,"departmentIds":[]}"""),
                (HttpMethod.Put, $"/api/admin/documents/{targetDocument}/departments", """{"isSharedAcrossDepartments":true,"departmentIds":[]}""")
            };
            foreach (var command in commands)
            {
                using var response = await host.SendAsync(command.Method, command.Path, command.Body);
                await Error(response, role == "admin" ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden);
                Assert.False(response.Headers.Contains("X-API-Implementation"));
            }
            using (var foreign = await host.SendAsync(HttpMethod.Get, $"/api/documents/{document.Id}"))
                await Error(foreign, role == "auditor" ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound);

            // A client-selected fixture must never replace authorization on real data routes.
            foreach (var (url, scenario) in new[] { ($"/api/documents/{document.Id}", "Documents_Get.success"),
                         ($"/api/documents/{document.Id}/download", "Documents_Download.success") })
            {
                host.Client.DefaultRequestHeaders.Add("X-Fixture-Scenario", scenario);
                try
                {
                    using var response = await host.SendAsync(HttpMethod.Get, url);
                    await Error(response, role == "auditor" ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound);
                    Assert.False(response.Headers.Contains("X-API-Implementation"));
                    Assert.False(response.Headers.Contains("X-Fixture-Scenario"));
                }
                finally { host.Client.DefaultRequestHeaders.Remove("X-Fixture-Scenario"); }
            }

            var fixtures = JsonNode.Parse(await host.Client.GetStringAsync("/openapi/fixtures.json"))!;
            var count = 0;
            foreach (var path in fixtures["paths"]!.AsObject())
                foreach (var operation in path.Value!.AsObject())
                {
                    var id = operation.Value!["operationId"]!.GetValue<string>();
                    var scenario = Scenario(id);
                    var url = Regex.Replace(path.Key, "\\{[^}]+\\}", document.Id.ToString());
                    using var response = await host.SendAsync(new HttpMethod(operation.Key), url, scenario["request"]!["body"]?.ToJsonString());
                    if (!Allowed(role, id))
                    {
                        await Error(response, HttpStatusCode.Forbidden);
                        Assert.False(response.Headers.Contains("X-API-Implementation"));
                    }
                    else
                    {
                        Assert.Equal(enabled ? scenario["response"]!["status"]!.GetValue<int>() : 501, (int)response.StatusCode);
                        Assert.Equal(enabled ? "fixture" : "stub", response.Headers.GetValues("X-API-Implementation").Single());
                        await NoPrivateData(response);
                        if (!enabled) Assert.Equal("not_implemented", (await response.Content.ReadFromJsonAsync<ApiErrorResponse>())!.Code);
                    }
                    count++;
                }
            Assert.Equal(10, count);
            Assert.Equal(before, await Snapshot(isolated));
            Assert.Equal(0, host.Generator.Calls);
        }
    }

    private static bool Allowed(string role, string operation) => role == "admin" ||
        (operation == "AgentMessages_Send" && role is "user" or "department_head" or "knowledge_admin") ||
        (operation.StartsWith("AuditEvents_", StringComparison.Ordinal) && role == "auditor") ||
        (role == "knowledge_admin" &&
            (operation.StartsWith("AdminDocuments_", StringComparison.Ordinal) || operation.StartsWith("AdminJobs_", StringComparison.Ordinal) ||
             operation.StartsWith("Jobs_", StringComparison.Ordinal) ||
             operation.StartsWith("AdminKnowledgeSources_", StringComparison.Ordinal) && operation is not ("AdminKnowledgeSources_Create" or "AdminKnowledgeSources_Delete")));

    private static JsonNode Scenario(string operation)
    {
        foreach (var name in new[] { "planned-api.json", "management-api.json" })
        {
            using var stream = typeof(ApiFixtureResponses).Assembly.GetManifestResourceStream("Fixtures." + name)!;
            var result = JsonNode.Parse(stream)!["scenarios"]!.AsArray().SingleOrDefault(scenario => scenario!["id"]!.GetValue<string>() == operation + ".success");
            if (result is not null) return result;
        }
        throw new InvalidOperationException("No success fixture for " + operation);
    }
    private static async Task Error(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        var error = (await response.Content.ReadFromJsonAsync<ApiErrorResponse>())!;
        Assert.Equal(response.Headers.GetValues("X-Request-ID").Single(), error.RequestId);
        Assert.True(response.Headers.CacheControl!.NoStore);
        await NoPrivateData(response);
    }
    private static async Task NoPrivateData(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        foreach (var marker in new[] { "PRIVATE_GROUP_MARKER", "PRIVATE_DEPARTMENT_MARKER", "PRIVATE_DOCUMENT_MARKER", "PRIVATE_SOURCE_MARKER", "PRIVATE_AGENT_MARKER", "REMAINING_API_TEST_PASSWORD" })
            Assert.DoesNotContain(marker, text);
    }
    private static async Task<string> Snapshot(Database isolated)
    {
        await using var database = isolated.CreateContext();
        return JsonSerializer.Serialize(new
        {
            Users = await database.Users.OrderBy(user => user.Id).Select(user => new { user.Id, user.Username, user.Role }).ToArrayAsync(),
            Groups = await database.Groups.OrderBy(group => group.Id).Select(group => new { group.Id, group.Name }).ToArrayAsync(),
            Documents = await database.Documents.OrderBy(document => document.Id).Select(document => new { document.Id, document.OwnerId, document.RelativePath, document.IsEnabled, document.AccessVersion }).ToArrayAsync(),
            Sources = await database.KnowledgeSources.OrderBy(source => source.Id).Select(source => new { source.Id, source.Name, source.IsEnabled, source.ChangeVersion }).ToArrayAsync(),
            Versions = await database.AgentVersions.CountAsync(),
            Chats = await database.Chats.CountAsync(),
            Messages = await database.ChatMessages.CountAsync(),
            Jobs = await database.ProcessingJobs.CountAsync(),
            Memberships = await database.GroupMemberships.CountAsync(),
            UserDepartments = await database.UserDepartments.CountAsync(),
            AgentDepartments = await database.AgentDepartments.CountAsync(),
            SourceDepartments = await database.KnowledgeSourceDepartments.CountAsync(),
            DocumentDepartments = await database.DocumentDepartments.CountAsync(),
            SharedAgents = await database.DepartmentSharedAgents.CountAsync(),
            SharedSources = await database.DepartmentSharedSources.CountAsync(),
            SharedDocuments = await database.DepartmentSharedDocuments.CountAsync(),
            AgentUsers = await database.AgentUserAccess.CountAsync(),
            AgentGroups = await database.AgentGroupAccess.CountAsync(),
            SourceUsers = await database.KnowledgeSourceUserAccess.CountAsync(),
            SourceGroups = await database.KnowledgeSourceGroupAccess.CountAsync(),
            DocumentUsers = await database.DocumentUserAccess.CountAsync(),
            DocumentGroups = await database.DocumentGroupAccess.CountAsync(),
            AuditUsers = await database.AuditUserAccess.CountAsync(),
            AuditGroups = await database.AuditGroupAccess.CountAsync(),
            DomainAudit = await database.AuditEvents.CountAsync(entry => entry.EntityType != "authentication")
        });
    }
    private static AppUser User(string name, string role)
    {
        var user = new AppUser { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role };
        user.PasswordHash = new UserPasswordHasher().Hash(user, "REMAINING_API_TEST_PASSWORD"); return user;
    }
}
