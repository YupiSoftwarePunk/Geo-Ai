using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresGeologicalDraftTests
{
    [PostgreSqlFact]
    public async Task RealDocumentsAclAndConfirmedSamplingFeedBothDraftTemplates()
    {
        await using var isolated = await Database.CreateAsync();
        AppUser User(string name, string role)
        {
            var user = new AppUser { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role };
            user.PasswordHash = new UserPasswordHasher().Hash(user, "SYNTHETIC_DRAFT_PASSWORD"); return user;
        }
        var owner = User("draft-owner", "admin"); var reader = User("draft-reader", "user");
        Guid sourceId, otherSourceId;
        await using (var db = isolated.CreateContext())
        {
            await db.Database.MigrateAsync(); db.Users.AddRange(owner, reader); await db.SaveChangesAsync();
            var sources = new KnowledgeSourceService(new EfKnowledgeSourceStore(db));
            sourceId = (await sources.SaveAsync(owner.Id, null, "geological-drafts", "", true, [], [], "fixture", default)).Id;
            otherSourceId = (await sources.SaveAsync(owner.Id, null, "outside-drafts", "", true, [], [], "fixture", default)).Id;
        }
        AgentVersion version;
        await using (var db = isolated.CreateContext())
            version = await new AgentConfigurationService(new EfAgentConfigurationStore(db)).SaveAsync(owner.Id, null,
                PostgresAgentConfigurationTests.Request([reader.Id], [], [sourceId]) with { AllowedTools = ["sampling_analysis"] }, "fixture", default);
        var chat = new Chat
        {
            UserId = reader.Id,
            AgentId = version.AgentId,
            AgentVersionId = version.Id,
            Title = "draft",
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow
        };
        await using (var db = isolated.CreateContext()) { db.Chats.Add(chat); await db.SaveChangesAsync(); }
        using var model = new ConversationContextTests.Model();
        await using var host = await Host.StartAsync(configureServices: services =>
        {
            services.AddSingleton(TestPromptLimits.AgentModels);
            services.AddScoped(_ => isolated.CreateContext()); services.AddScoped<IAccountStore, EfAccountStore>();
            services.AddScoped<IChatStore, EfChatStore>(); services.AddScoped<IAgentChatStore, EfAgentChatStore>();
            services.AddScoped<IAgentMessageStore, EfAgentMessageStore>(); services.AddScoped<IAgentConfigurationStore, EfAgentConfigurationStore>();
            services.AddScoped<ISamplingContextStore, EfSamplingContextStore>(); services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>();
            services.AddScoped<IAgentDocumentStore, EfAgentDocumentStore>(); services.AddScoped<IDocumentLibrary, FileDocumentLibrary>();
            services.AddSingleton(new GeologicalDraftLimits(3, 100, 100000));
            services.AddScoped(provider => new SamplingAnalysisService(provider.GetRequiredService<IDocumentCatalogStore>(), 10, 100000));
            services.AddSingleton<IDocumentContentReader>(provider => new DocumentContentReader(provider.GetRequiredService<BackendOptions>() with
            {
                Extraction = new DocumentExtractionOptions
                {
                    Csv = new CsvExtractionOptions
                    {
                        MaxBytes = 10000,
                        MaxRows = 20,
                        MaxColumns = 10,
                        MaxCells = 200,
                        Delimiter = ';',
                        HeaderRow = 1
                    }
                }
            }, settings: TestDocumentLimits.Settings));
            services.AddSingleton(provider => new RagPipeline(provider.GetRequiredService<BackendOptions>(), model, provider.GetRequiredService<IDocumentScopeValidator>()));
            services.AddSingleton<IAgentAnswerGenerator>(provider => provider.GetRequiredService<RagPipeline>());
            services.AddSingleton<IGeologicalDraftSummarizer>(provider => provider.GetRequiredService<RagPipeline>());
        });
        var root = host.Services.GetRequiredService<BackendOptions>().Storage.DocumentRoot;
        const string reservesText = "Запасы: 10 т";
        await File.WriteAllTextAsync(Path.Combine(root, "reserves.txt"), reservesText);
        await File.WriteAllTextAsync(Path.Combine(root, "sampling.csv"), "Начало (м);Конец (м);Содержание (%);Скважина\n0;1;2,5;К-1\n2;3;9,5;К-1");
        await File.WriteAllTextAsync(Path.Combine(root, "outside.txt"), "Запасы: 999 т");
        var readerService = host.Services.GetRequiredService<IDocumentContentReader>();
        var report = new Document { OwnerId = owner.Id, RelativePath = "reserves.txt", Users = [new() { UserId = reader.Id }], KnowledgeSources = [new() { KnowledgeSourceId = sourceId }] };
        var table = new Document { OwnerId = owner.Id, RelativePath = "sampling.csv", Users = [new() { UserId = reader.Id }], KnowledgeSources = [new() { KnowledgeSourceId = sourceId }] };
        var outside = new Document { OwnerId = owner.Id, RelativePath = "outside.txt", Users = [new() { UserId = reader.Id }], KnowledgeSources = [new() { KnowledgeSourceId = otherSourceId }] };
        var unselected = new Document { OwnerId = owner.Id, RelativePath = "unselected.txt", ContentHash = new string('a', 64),
            Users = [new() { UserId = reader.Id }], KnowledgeSources = [new() { KnowledgeSourceId = sourceId }] };
        (await readerService.ReadAsync(report.RelativePath, default)).ApplyTo(report);
        (await readerService.ReadAsync(table.RelativePath, default)).ApplyTo(table);
        (await readerService.ReadAsync(outside.RelativePath, default)).ApplyTo(outside);
        await using (var db = isolated.CreateContext()) { db.Documents.AddRange(report, table, outside, unselected); await db.SaveChangesAsync(); }
        using (var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"draft-reader","password":"SYNTHETIC_DRAFT_PASSWORD"}""")) Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var sampling = new SamplingAnalysisRequest(table.Id, table.ContentHash, "csv-1", 1, 2, 3, 4, [2, 3], "м", "%", "ru-RU", 2, 0, 8);
        using (var response = await host.SendAsync(HttpMethod.Post, $"/api/agent-chats/{chat.Id}/tools/sampling_analysis",
            JsonSerializer.Serialize(new { confirmed = true, arguments = sampling }, new JsonSerializerOptions(JsonSerializerDefaults.Web))))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        foreach (var goal in new[] { "summary", "report" })
        {
            using var response = await host.SendAsync(HttpMethod.Post, $"/api/agent-chats/{chat.Id}/geological-drafts",
                JsonSerializer.Serialize(new { goal, documentIds = new[] { report.Id, table.Id }, includeSamplingAnalysis = true }));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var draft = (await response.Content.ReadFromJsonAsync<GeologicalDraft>())!;
            Assert.True(draft.RequiresSpecialistReview);
            Assert.Equal(7m, draft.SamplingAnalysis!.Comparison!.Difference);
            Assert.Equal(table.Id, draft.SamplingAnalysis.Comparison.FirstCell.DocumentId);
            Assert.Equal(2, draft.SamplingAnalysis.Comparison.FirstCell.Row);
            var reserves = draft.Sections.Single(section => section.Title == "Запасы и ресурсы");
            var fact = Assert.Single(reserves.Statements);
            Assert.Equal(report.Id, fact.Citation.DocumentId); Assert.Equal(report.ContentHash, fact.Citation.ContentHash);
            Assert.Contains("10 т", fact.Text); Assert.DoesNotContain("999", fact.Text);
            Assert.Contains(draft.Sections, section => section.Title == "Координаты" && section.Placeholder != null);
            Assert.All(draft.Sections, section => Assert.Contains(section.Warnings, warning => warning.Contains("ТРЕБУЕТ ПРОВЕРКИ")));
        }
        using (var denied = await host.SendAsync(HttpMethod.Post, $"/api/agent-chats/{chat.Id}/geological-drafts",
            JsonSerializer.Serialize(new { goal = "report", documentIds = new[] { outside.Id } }))) Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        await File.AppendAllTextAsync(Path.Combine(root, report.RelativePath), "\nФайл изменён без публикации новой версии.");
        using (var changed = await host.SendAsync(HttpMethod.Post, $"/api/agent-chats/{chat.Id}/geological-drafts",
            JsonSerializer.Serialize(new { goal = "report", documentIds = new[] { report.Id } }))) Assert.Equal(HttpStatusCode.Forbidden, changed.StatusCode);
        await File.WriteAllTextAsync(Path.Combine(root, report.RelativePath), reservesText);
        await using (var db = isolated.CreateContext()) await db.DocumentUserAccess.Where(item => item.DocumentId == table.Id && item.UserId == reader.Id).ExecuteDeleteAsync();
        using (var denied = await host.SendAsync(HttpMethod.Post, $"/api/agent-chats/{chat.Id}/geological-drafts",
            JsonSerializer.Serialize(new { goal = "report", documentIds = new[] { report.Id, table.Id }, includeSamplingAnalysis = true }))) Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }
}
