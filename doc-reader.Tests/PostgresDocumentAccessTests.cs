using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using doc_reader.Application.Contracts;
using QueryResponse = doc_reader.Application.DTO.Chats.QueryResponse;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Application.Options;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Qdrant.Client;
using Qdrant.Client.Grpc;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresDocumentAccessTests
{
    [PostgreSqlFact]
    public async Task ActualHttpQueryWorksForAssignedDocumentsAndStopsAfterRevocation()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var host = await ApiErrorHttpTests.TestHost.StartAsync(failGeneration: false, configureServices: services =>
        {
            services.AddScoped<ChatDbContext>(_ => fixture.Database.CreateContext());
            services.AddScoped<IAccountStore, EfAccountStore>();
            services.AddScoped<IChatStore, EfChatStore>();
            services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>();
            services.AddScoped<IDocumentLibrary, FileDocumentLibrary>();
            services.AddSingleton<IDocumentContentReader>(new DocumentContentReader(fixture.Options, settings: TestDocumentLimits.Settings));
        });
        using (var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"reader-test","password":"MAINTENANCE_TEST_PASSWORD"}"""))
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var document = await fixture.RegisterAsync("shared.txt", fixture.Owner.Id, [fixture.Reader.Id], []);
        await fixture.RegisterAsync("private.txt", fixture.Other.Id, [], []);
        File.Delete(Path.Combine(fixture.Root, "private.txt")); // An unassigned file must not even be opened.
        using (var response = await host.SendAsync(HttpMethod.Post, "/query", """{"prompt":"question","useDocuments":true}"""))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<QueryResponse>();
            Assert.True(body!.UsedDocuments);
            Assert.Equal(new[] { "shared.txt" }, body.Sources);
            Assert.Equal("SHARED_ALLOWED", Assert.Single(host.Generator.Documents).Text);
        }
        await fixture.EditAsync(service => service.ReplaceAccessAsync(fixture.Admin.Id, document.Id, [], [], "test-revoke-http", default));
        using var denied = await host.SendAsync(HttpMethod.Post, "/query", """{"prompt":"question","useDocuments":true}""");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var error = await denied.Content.ReadFromJsonAsync<ApiErrorResponse>();
        Assert.Equal("access_denied", error!.Code);
        Assert.Equal(host.RequestId, error.RequestId);
        Assert.Equal(1, host.Generator.Calls);
        using (var logout = await host.SendAsync(HttpMethod.Post, "/api/auth/logout")) Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        using (var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"admin-test","password":"MAINTENANCE_TEST_PASSWORD"}"""))
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var deletion = await host.SendAsync(HttpMethod.Delete, $"/api/users/{fixture.Owner.Id}");
        Assert.Equal(HttpStatusCode.Conflict, deletion.StatusCode);
        Assert.Equal("user_owns_documents", (await deletion.Content.ReadFromJsonAsync<ApiErrorResponse>())!.Code);
    }

    [PostgreSqlFact]
    public async Task DirectGroupOwnerAndRoleBoundariesPersistAndChangesAreAuditedAtomically()
    {
        await using var fixture = await Fixture.CreateAsync();
        var first = await fixture.RegisterAsync("shared.txt", fixture.Owner.Id, [fixture.Reader.Id], [fixture.Group.Id]);
        await fixture.RegisterAsync("private.txt", fixture.Other.Id, [], []);
        await using (var database = fixture.Database.CreateContext())
        {
            var library = fixture.Library(database, fixture.Reader.Id);
            var loaded = Assert.Single(await library.LoadAsync(default));
            Assert.Equal("SHARED_ALLOWED", loaded.Text);
            Assert.Equal(first.Id, loaded.DocumentId);
            Assert.Equal(fixture.Reader.Id, loaded.RequestedByUserId);
            Assert.Single(await fixture.Library(database, fixture.Head.Id).LoadAsync(default));
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => fixture.Library(database, fixture.Admin.Id).LoadAsync(default));
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => fixture.Library(database, fixture.Auditor.Id).LoadAsync(default));
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => fixture.Library(database, Guid.NewGuid()).LoadAsync(default));
        }

        await fixture.EditAsync(service => service.ReplaceAccessAsync(fixture.Admin.Id, first.Id, [], [], "test-revoke", default));
        await using (var database = fixture.Database.CreateContext())
        {
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => fixture.Library(database, fixture.Reader.Id).LoadAsync(default));
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => fixture.Library(database, fixture.Head.Id).LoadAsync(default));
            Assert.Single(await fixture.Library(database, fixture.Owner.Id).LoadAsync(default));
        }

        await fixture.EditAsync(service => service.ReplaceAccessAsync(fixture.Admin.Id, first.Id, [], [fixture.Group.Id], "test-group", default));
        await using (var database = fixture.Database.CreateContext())
        {
            await database.GroupMemberships.Where(member => member.UserId == fixture.Head.Id).ExecuteDeleteAsync();
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => fixture.Library(database, fixture.Head.Id).LoadAsync(default));
        }

        await using (var database = fixture.Database.CreateContext())
        {
            var before = await database.AuditEvents.CountAsync();
            var service = fixture.Catalog(database);
            await Assert.ThrowsAsync<DbUpdateException>(() => service.ReplaceAccessAsync(fixture.Admin.Id, first.Id,
                [Guid.NewGuid()], [], "test-invalid-grant", default));
            Assert.Equal(before, await database.AuditEvents.AsNoTracking().CountAsync());
        }
        await using (var database = fixture.Database.CreateContext())
        {
            Assert.Single(await database.DocumentGroupAccess.Where(access => access.DocumentId == first.Id).ToArrayAsync());
            Assert.Empty(await database.AuditEvents.Where(entry => entry.RequestId == "test-invalid-grant").ToArrayAsync());
            Assert.All(await database.AuditEvents.ToArrayAsync(), entry =>
            {
                Assert.Equal(fixture.Admin.Id, entry.ActorUserId);
                Assert.DoesNotContain("SHARED_ALLOWED", entry.Changes ?? "");
                Assert.DoesNotContain("PRIVATE_UNASSIGNED", entry.Changes ?? "");
            });
        }
        await fixture.EditAsync(service => service.SetOwnerAsync(fixture.Admin.Id, first.Id, fixture.Other.Id, "test-owner", default));
        await using (var database = fixture.Database.CreateContext())
        {
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => fixture.Library(database, fixture.Owner.Id).LoadAsync(default));
            Assert.Equal(2, (await fixture.Library(database, fixture.Other.Id).LoadAsync(default)).Count);
        }
        await fixture.EditAsync(service => service.SetEnabledAsync(fixture.Admin.Id, first.Id, false, "test-disable", default));
        await using (var database = fixture.Database.CreateContext())
            Assert.Single(await fixture.Library(database, fixture.Other.Id).LoadAsync(default));
        await fixture.EditAsync(service => service.SetEnabledAsync(fixture.Admin.Id, first.Id, true, "test-enable", default));
        await using (var database = fixture.Database.CreateContext())
            Assert.Equal(2, (await fixture.Library(database, fixture.Other.Id).LoadAsync(default)).Count);
    }

    [PostgreSqlFact]
    public async Task RevocationBlocksHistoryAndDerivedContextWhileFilesRequireExplicitRefresh()
    {
        await using var fixture = await Fixture.CreateAsync();
        var document = await fixture.RegisterAsync("shared.txt", fixture.Owner.Id, [fixture.Reader.Id], []);
        Guid chatId;
        await using (var database = fixture.Database.CreateContext())
        {
            var current = new CurrentUser(fixture.Reader.Id);
            var generator = new ApplicationServicesTests.FakeGenerator();
            var service = new ChatService(new EfChatStore(database), generator, new ChatHistoryOptions(12), PaginationOptions.Default,
                NullLogger<ChatService>.Instance, current, fixture.Library(database, current.UserId), new AllowGenerationAccess(), new ImmediateInferenceExecutor(), inputLimits: TestPromptLimits.Default);
            var chat = await service.CreateAsync("safe chat", default);
            chatId = chat.Id;
            await service.SendMessageAsync(chatId, "question", true, null, default);
            await service.SendMessageAsync(chatId, "follow-up without RAG", false, null, default);
            Assert.Equal(4, await database.Set<MessageDocumentReference>().CountAsync());
            Assert.All(await database.ChatMessages.ToArrayAsync(), message => Assert.True(message.DocumentAccessTracked));
        }
        await fixture.EditAsync(service => service.ReplaceAccessAsync(fixture.Admin.Id, document.Id, [], [], "test-revoke", default));
        await using (var database = fixture.Database.CreateContext())
        {
            var current = new CurrentUser(fixture.Reader.Id);
            var generator = new ApplicationServicesTests.FakeGenerator();
            var service = new ChatService(new EfChatStore(database), generator, new ChatHistoryOptions(12), PaginationOptions.Default,
                NullLogger<ChatService>.Instance, current, fixture.Library(database, current.UserId), new AllowGenerationAccess(), new ImmediateInferenceExecutor(), inputLimits: TestPromptLimits.Default);
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => service.GetMessagesAsync(chatId, new(), default));
            await service.SendMessageAsync(chatId, "new ordinary question", false, null, default);
            Assert.Empty(generator.History);
            Assert.Equal(4, await database.Set<MessageDocumentReference>().CountAsync());
        }

        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "shared.txt"), "NEW_APPROVED_VERSION");
        await using (var database = fixture.Database.CreateContext())
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => fixture.Library(database, fixture.Owner.Id).LoadAsync(default));
        await fixture.EditAsync(service => service.RefreshAsync(fixture.Admin.Id, document.Id, "test-refresh", default));
        await using (var database = fixture.Database.CreateContext())
            Assert.Equal("NEW_APPROVED_VERSION", Assert.Single(await fixture.Library(database, fixture.Owner.Id).LoadAsync(default)).Text);
        await fixture.EditAsync(service => service.SetEnabledAsync(fixture.Admin.Id, document.Id, false, "test-disable", default));
        await using (var database = fixture.Database.CreateContext())
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => fixture.Library(database, fixture.Owner.Id).LoadAsync(default));
    }

    [PostgreSqlFact]
    public async Task PopulatedAccessMetadataSurvivesRepeatedMigrationsAndRejectsDestructiveDown()
    {
        await using var fixture = await Fixture.CreateAsync();
        var document = await fixture.RegisterAsync("shared.txt", fixture.Owner.Id, [fixture.Reader.Id], []);
        await using var database = fixture.Database.CreateContext();
        await database.Database.MigrateAsync();
        Assert.Single(await database.Documents.ToArrayAsync());
        Assert.Single(await database.DocumentUserAccess.ToArrayAsync());
        Assert.Single(await database.AuditEvents.ToArrayAsync());
        // Exercise the older ACL migration's guard, not BE-11's independent metadata guard.
        await database.Documents.ExecuteUpdateAsync(update => update.SetProperty(row => row.Extraction, (DocumentExtractionMetadata?)null));
        await database.DocumentFragments.ExecuteUpdateAsync(update => update.SetProperty(row => row.Origin, (DocumentFragmentOrigin?)null));
        // This isolated fixture intentionally exercises the older ACL guard, not the
        // newer independent guard that protects retained source-version bytes.
        await database.Database.ExecuteSqlRawAsync("DELETE FROM document_version_bytes");
        var error = await Assert.ThrowsAsync<PostgresException>(() => database.GetService<IMigrator>()
            .MigrateAsync("20261027105519_SpecificationRolesAndAccess"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Equal(10, (await database.Database.GetAppliedMigrationsAsync()).Count());
        await database.Database.MigrateAsync();
        Assert.Equal(document.Id, (await database.Documents.AsNoTracking().SingleAsync()).Id);
        var accounts = new AccountService(new EfAccountStore(database), new EfChatStore(database), new UserPasswordHasher(),
            new CurrentUser(fixture.Admin.Id), PaginationOptions.Default, fixture.Library(database, fixture.Admin.Id), SessionLifetimeOptions.Default, TimeProvider.System, doc_reader.Application.Options.LoginProtectionOptions.Default);
        Assert.Equal(DeleteAccountResult.OwnedDocuments, await accounts.DeleteAsync(fixture.Owner.Id, "account-delete", default));
    }

    [PostgreSqlFact]
    public async Task LegacyDocumentHistoryIsKeptButNeverReusedWithoutProvenance()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var database = fixture.Database.CreateContext();
        var chat = new Chat { UserId = fixture.Reader.Id, Title = "legacy", CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        database.Chats.Add(chat);
        database.ChatMessages.Add(new ChatMessage { ChatId = chat.Id, UsedDocuments = true, Content = "LEGACY_PRIVATE", Role = ChatMessageRole.Assistant, Status = ChatMessageStatus.Completed, CreatedAtUtc = DateTime.UtcNow });
        await database.SaveChangesAsync();
        var store = new EfChatStore(database);
        Assert.Empty(await store.GetHistoryAsync(fixture.Reader.Id, chat.Id, 0, 12, default));
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => store.GetMessagesAsync(fixture.Reader.Id, chat.Id, null, 12, default));
        Assert.Equal("LEGACY_PRIVATE", (await database.ChatMessages.SingleAsync()).Content);
    }

    [PostgreSqlFact]
    public async Task MaintenanceAuthenticatesTheActorAndNeverPrintsPasswordsOrPrivateText()
    {
        await using var fixture = await Fixture.CreateAsync();
        Guid sourceId;
        await using (var setup = fixture.Database.CreateContext())
        {
            (await setup.Set<SystemSettings>().SingleAsync()).MaxFileSizeBytes = 100_000_000;
            await setup.SaveChangesAsync();
            sourceId = (await new KnowledgeSourceService(new EfKnowledgeSourceStore(setup)).SaveAsync(fixture.Admin.Id, null, "Maintenance source", "", true, [], [], "source-setup", default)).Id;
        }
        var result = await fixture.CommandAsync("admin-test", "MAINTENANCE_TEST_PASSWORD", "register", "--file", "shared.txt", "--owner", fixture.Owner.Id.ToString(), "--users", fixture.Reader.Id.ToString(), "--sources", sourceId.ToString());
        Assert.Equal(0, result.ExitCode);
        using var success = JsonDocument.Parse(result.Output);
        var id = success.RootElement.GetProperty("documentId").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        await using (var registered = fixture.Database.CreateContext())
            Assert.Equal(sourceId, (await registered.DocumentKnowledgeSources.SingleAsync()).KnowledgeSourceId);
        var cleared = await fixture.CommandAsync("admin-test", "MAINTENANCE_TEST_PASSWORD", "sources", "--id", id.ToString(), "--sources", "none");
        Assert.Equal(0, cleared.ExitCode);
        await using (var readerContext = fixture.Database.CreateContext())
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new EfDocumentCatalogStore(readerContext)
                .SetEnabledAsync(fixture.Reader.Id, id, false, "denied-state", default));
        var denied = await fixture.CommandAsync("reader-test", "MAINTENANCE_TEST_PASSWORD", "disable", "--id", id.ToString());
        Assert.Equal(3, denied.ExitCode);
        Assert.Contains("access_denied", denied.Output);
        var invalid = await fixture.CommandAsync("admin-test", "WRONG_SECRET_PASSWORD", "disable", "--id", id.ToString());
        Assert.Equal(3, invalid.ExitCode);
        Assert.Contains("invalid_credentials", invalid.Output);
        foreach (var output in new[] { result.Output, cleared.Output, denied.Output, invalid.Output })
        {
            Assert.DoesNotContain("MAINTENANCE_TEST_PASSWORD", output);
            Assert.DoesNotContain("WRONG_SECRET_PASSWORD", output);
            Assert.DoesNotContain("SHARED_ALLOWED", output);
            Assert.DoesNotContain("Password=", output);
        }
        await using var database = fixture.Database.CreateContext();
        Assert.All(await database.AuditEvents.Where(entry => entry.EntityType != "authentication").ToArrayAsync(), entry => Assert.Equal(fixture.Admin.Id, entry.ActorUserId));
        Assert.All(await database.AuditEvents.Where(entry => entry.Action == "authentication.login_failed").ToArrayAsync(), entry => Assert.Null(entry.ActorUserId));
        Assert.Empty(await database.DocumentKnowledgeSources.ToArrayAsync());
        Assert.Empty(await database.AuthSessions.ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task RealVectorSearchSeparatesUsersAndRechecksRevocationBeforeAndAfterGeneration()
    {
        var port = int.Parse(Environment.GetEnvironmentVariable("GEO_AI_TEST_QDRANT_GRPC_PORT") ?? throw new InvalidOperationException("Run smoke-database.ps1 with its isolated Qdrant service."));
        await using var fixture = await Fixture.CreateAsync();
        var first = await fixture.RegisterAsync("shared.txt", fixture.Owner.Id, [fixture.Reader.Id], []);
        await fixture.RegisterAsync("private.txt", fixture.Owner.Id, [fixture.Other.Id], []);
        var services = new ServiceCollection();
        services.AddDbContext<ChatDbContext>(options => options.UseNpgsql(fixture.Database.ConnectionString));
        services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>();
        await using var provider = services.BuildServiceProvider();
        var validator = new DocumentScopeValidator(provider.GetRequiredService<IServiceScopeFactory>());
        var options = fixture.Options with { Vector = new("acl-test-" + Guid.NewGuid().ToString("N"), 4), Endpoints = fixture.Options.Endpoints with { QdrantHost = "127.0.0.1", QdrantGrpcPort = port } };
        using var modelA = new SyntheticModel();
        using var modelB = new SyntheticModel();
        var pipelineA = new RagPipeline(TestInferenceLimits.WithIndexing(options), modelA, validator);
        var pipelineB = new RagPipeline(TestInferenceLimits.WithIndexing(options), modelB, validator);
        IReadOnlyList<SourceDocument> scopeA, scopeB;
        await using (var database = fixture.Database.CreateContext()) scopeA = await fixture.Library(database, fixture.Reader.Id).LoadAsync(default);
        await using (var database = fixture.Database.CreateContext()) scopeB = await fixture.Library(database, fixture.Other.Id).LoadAsync(default);
        await pipelineA.IndexAsync(Assert.Single(scopeA), _ => Task.CompletedTask, default);
        await pipelineB.IndexAsync(Assert.Single(scopeB), _ => Task.CompletedTask, default);
        var answers = await Task.WhenAll(
            pipelineA.AnswerInConversationAsync("question", [], true, scopeA),
            pipelineB.AnswerInConversationAsync("question", [], true, scopeB));
        Assert.Contains("SHARED_ALLOWED", answers[0].Answer);
        Assert.DoesNotContain("PRIVATE_UNASSIGNED", answers[0].Answer);
        Assert.Contains("PRIVATE_UNASSIGNED", answers[1].Answer);
        Assert.DoesNotContain("SHARED_ALLOWED", answers[1].Answer);
        var vectors = new QdrantClient("127.0.0.1", port);
        Assert.Equal(2UL, await vectors.CountAsync(options.Vector.Collection));
        await vectors.UpsertAsync(options.Vector.Collection, [new PointStruct
        {
            Id = new PointId { Uuid = Guid.NewGuid().ToString() }, Vectors = new float[] { 1, 0, 0, 0 },
            Payload = { ["text"] = "LEGACY_GLOBAL_SECRET", ["source"] = "legacy.txt" }
        }]);
        var again = await pipelineA.AnswerInConversationAsync("question", [], true, scopeA);
        Assert.DoesNotContain("LEGACY_GLOBAL_SECRET", again.Answer);
        Assert.Equal(3UL, await vectors.CountAsync(options.Vector.Collection));

        modelA.OnEmbed = () => fixture.EditAsync(service => service.ReplaceAccessAsync(fixture.Admin.Id, first.Id, [], [], "revoke-before-search", default));
        var calls = modelA.ChatCalls;
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => pipelineA.AnswerInConversationAsync("question", [], true, scopeA));
        Assert.Equal(calls, modelA.ChatCalls);
        await fixture.EditAsync(service => service.ReplaceAccessAsync(fixture.Admin.Id, first.Id, [fixture.Reader.Id], [], "restore", default));
        await using (var database = fixture.Database.CreateContext()) scopeA = await fixture.Library(database, fixture.Reader.Id).LoadAsync(default);
        modelA.OnEmbed = null;
        await pipelineA.IndexAsync(Assert.Single(scopeA), _ => Task.CompletedTask, default);
        modelA.OnChat = () => fixture.EditAsync(service => service.ReplaceAccessAsync(fixture.Admin.Id, first.Id, [], [], "revoke-during-generation", default));
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => pipelineA.AnswerInConversationAsync("question", [], true, scopeA));
        Assert.Equal(calls + 1, modelA.ChatCalls);
    }

    private sealed class SyntheticModel : HttpMessageHandler
    {
        public int ChatCalls { get; private set; }
        public Func<Task>? OnEmbed { get; set; }
        public Func<Task>? OnChat { get; set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            object response;
            if (request.RequestUri!.AbsolutePath == "/api/embed")
            {
                if (OnEmbed is not null) await OnEmbed();
                response = new { embeddings = Enumerable.Range(0, body.RootElement.GetProperty("input").GetArrayLength()).Select(_ => new[] { 1f, 0, 0, 0 }).ToArray() };
            }
            else
            {
                ChatCalls++;
                if (OnChat is not null) await OnChat();
                var messages = body.RootElement.GetProperty("messages");
                Assert.DoesNotContain("SHARED_ALLOWED", messages[0].GetProperty("content").GetString());
                Assert.DoesNotContain("PRIVATE_UNASSIGNED", messages[0].GetProperty("content").GetString());
                var content = EvidenceModelFixture.Respond(messages, "MODEL_PRIVATE_RESPONSE");
                response = new { model = "synthetic", message = new { role = "assistant", content }, done = true };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(response), Encoding.UTF8, "application/json") };
        }
    }

    private sealed class CurrentUser(Guid id) : ICurrentUser
    {
        public Guid UserId => id;
        public Guid SessionId => Guid.Empty;
    }

    private sealed class Fixture(Database database, string root, BackendOptions options) : IAsyncDisposable
    {
        public Database Database => database;
        public string Root => root;
        public BackendOptions Options => options;
        public AppUser Admin { get; } = User("admin-test", "admin");
        public AppUser Owner { get; } = User("owner-test", "user");
        public AppUser Reader { get; } = User("reader-test", "knowledge_admin");
        public AppUser Head { get; } = User("head-test", "department_head");
        public AppUser Other { get; } = User("other-test", "user");
        public AppUser Auditor { get; } = User("auditor-test", "auditor");
        public AppGroup Group { get; } = new() { Name = "Explicitly assigned team" };
        public static async Task<Fixture> CreateAsync()
        {
            var database = await PostgresIdentityMigrationTests.IsolatedDatabase.CreateAsync();
            var root = Path.Combine(Path.GetTempPath(), "geo-ai-documents-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var options = BackendOptions.Read(new ConfigurationBuilder().Build(), root) with { Storage = new(root, Path.Combine(root, "keys")) };
            var fixture = new Fixture(database, root, options);
            await File.WriteAllTextAsync(Path.Combine(root, "shared.txt"), "SHARED_ALLOWED");
            await File.WriteAllTextAsync(Path.Combine(root, "private.txt"), "PRIVATE_UNASSIGNED");
            await using var context = database.CreateContext();
            await context.Database.MigrateAsync();
            context.Users.AddRange(fixture.Admin, fixture.Owner, fixture.Reader, fixture.Head, fixture.Other, fixture.Auditor);
            context.Groups.Add(fixture.Group);
            context.GroupMemberships.AddRange(new GroupMembership { GroupId = fixture.Group.Id, UserId = fixture.Head.Id }, new GroupMembership { GroupId = fixture.Group.Id, UserId = fixture.Auditor.Id });
            await context.SaveChangesAsync();
            return fixture;
        }
        private static AppUser User(string name, string role)
        {
            var user = new AppUser { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role };
            user.PasswordHash = new UserPasswordHasher().Hash(user, "MAINTENANCE_TEST_PASSWORD");
            return user;
        }
        public DocumentCatalogService Catalog(ChatDbContext context) => new(new EfDocumentCatalogStore(context), new DocumentContentReader(options, settings: TestDocumentLimits.Settings));
        public FileDocumentLibrary Library(ChatDbContext context, Guid userId) => new(new EfDocumentCatalogStore(context), new DocumentContentReader(options, settings: TestDocumentLimits.Settings), new CurrentUser(userId));
        public async Task<doc_reader.Domain.Entities.Document> RegisterAsync(string path, Guid owner, Guid[] users, Guid[] groups)
        {
            await using var context = database.CreateContext();
            var document = await Catalog(context).RegisterAsync(Admin.Id, owner, path, users, groups, "test-registration", default);
            // Existing tests focus on ACL/ownership/file validation for common materials.
            context.DepartmentSharedDocuments.Add(new DepartmentSharedDocument { DocumentId = document.Id });
            await context.SaveChangesAsync();
            return document;
        }
        public async Task EditAsync(Func<DocumentCatalogService, Task> edit)
        {
            await using var context = database.CreateContext();
            await edit(Catalog(context));
        }
        public async Task<(int ExitCode, string Output)> CommandAsync(string username, string password, params string[] args)
        {
            var secretPath = Path.Combine(root, Guid.NewGuid().ToString("N") + ".secret");
            await File.WriteAllTextAsync(secretPath, password);
            var start = new ProcessStartInfo("dotnet") { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(typeof(doc_reader.Api.Controllers.AuthController).Assembly.Location);
            start.ArgumentList.Add("documents");
            foreach (var arg in args) start.ArgumentList.Add(arg);
            start.ArgumentList.Add("--username"); start.ArgumentList.Add(username);
            foreach (var key in new[] { "ConnectionStrings__ChatDatabase_FILE", "ConnectionStrings:ChatDatabase_FILE" }) start.Environment.Remove(key);
            start.Environment["ConnectionStrings__ChatDatabase"] = database.ConnectionString;
            start.Environment["DOCUMENT_ADMIN_PASSWORD_FILE"] = secretPath;
            start.Environment["DOCUMENT_ROOT"] = root;
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { await process.WaitForExitAsync(timeout.Token); }
            finally { if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } File.Delete(secretPath); }
            return (process.ExitCode, await stdout + await stderr);
        }
        public async ValueTask DisposeAsync()
        {
            await database.DisposeAsync();
            var resolved = Path.GetFullPath(root);
            if (!resolved.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(resolved).StartsWith("geo-ai-documents-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected test directory.");
            Directory.Delete(resolved, recursive: true);
        }
    }
}
