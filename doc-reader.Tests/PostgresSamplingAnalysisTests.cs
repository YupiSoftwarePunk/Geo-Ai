using System.Text.Json;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Contracts;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Persistence;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresSamplingAnalysisTests
{
    [PostgreSqlFact]
    public async Task ConfirmedAgentToolChecksRealAgentScopeDocumentAclAndCurrentAllowlist()
    {
        await using var isolated = await Database.CreateAsync();
        AppUser User(string name, string role)
        {
            var user = new AppUser { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role };
            user.PasswordHash = new UserPasswordHasher().Hash(user, "SYNTHETIC_SAMPLING_PASSWORD"); return user;
        }
        var owner = User("sampling-admin", "admin"); var reader = User("sampling-user", "user");
        Guid sourceId, outsideSourceId;
        await using (var database = isolated.CreateContext())
        {
            await database.Database.MigrateAsync(); database.Users.AddRange(owner, reader); await database.SaveChangesAsync();
            var sources = new KnowledgeSourceService(new EfKnowledgeSourceStore(database));
            sourceId = (await sources.SaveAsync(owner.Id, null, "samples", "", true, [], [], "seed", default)).Id;
            outsideSourceId = (await sources.SaveAsync(owner.Id, null, "outside", "", true, [], [], "seed", default)).Id;
        }
        var request = PostgresAgentConfigurationTests.Request([reader.Id], [], [sourceId]) with { AllowedTools = ["sampling_analysis"] };
        async Task<AgentVersion> Configure(Guid? id, doc_reader.Application.DTO.Agents.SaveAgentRequest configuration)
        {
            await using var database = isolated.CreateContext();
            return await new AgentConfigurationService(new EfAgentConfigurationStore(database)).SaveAsync(owner.Id, id, configuration, "sampling-test", default);
        }
        var version = await Configure(null, request);
        var chat = new Chat { UserId = reader.Id, AgentId = version.AgentId, AgentVersionId = version.Id, Title = "samples", CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        var snapshot = JsonSerializer.Serialize(SamplingTableAnalyzerTests.Snapshot());
        Document Document(Guid id, string path, Guid source) => new()
        {
            Id = id,
            OwnerId = owner.Id,
            RelativePath = path,
            ContentHash = SamplingTableAnalyzerTests.Hash,
            SpreadsheetData = snapshot,
            Users = [new() { UserId = reader.Id }],
            KnowledgeSources = [new() { KnowledgeSourceId = source }]
        };
        var document = Document(SamplingTableAnalyzerTests.DocumentId, "samples.xlsx", sourceId);
        var outside = Document(Guid.NewGuid(), "outside.xlsx", outsideSourceId);
        await using (var database = isolated.CreateContext()) { database.Documents.AddRange(document, outside); database.Chats.Add(chat); await database.SaveChangesAsync(); }
        await using var host = await Host.StartAsync(configureServices: services =>
        {
            services.AddSingleton(TestPromptLimits.AgentModels);
            services.AddScoped(_ => isolated.CreateContext()); services.AddScoped<IAccountStore, EfAccountStore>();
            services.AddScoped<IChatStore, EfChatStore>(); services.AddScoped<IAgentChatStore, EfAgentChatStore>();
            services.AddScoped<IAgentMessageStore, EfAgentMessageStore>(); services.AddScoped<ISamplingContextStore, EfSamplingContextStore>(); services.AddScoped<IAgentConfigurationStore, EfAgentConfigurationStore>();
            services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>(); services.AddScoped<IAgentDocumentStore, EfAgentDocumentStore>();
            services.AddSingleton<IAgentAnswerGenerator>(provider => new RagPipeline(provider.GetRequiredService<BackendOptions>(),
                new ConversationContextTests.Model { ResponseOverride = "untrusted model text 999" }, provider.GetRequiredService<IDocumentScopeValidator>()));
            services.AddScoped(provider => new SamplingAnalysisService(provider.GetRequiredService<IDocumentCatalogStore>(), 3, 100000));
        });
        using (var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"sampling-user","password":"SYNTHETIC_SAMPLING_PASSWORD"}"""))
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var path = $"/api/agent-chats/{chat.Id}/tools/sampling_analysis";
        string Body(doc_reader.Application.Models.SamplingAnalysisRequest value) => JsonSerializer.Serialize(new { confirmed = true, arguments = value }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using (var ok = await host.SendAsync(HttpMethod.Post, path, Body(SamplingTableAnalyzerTests.Request())))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            using var payload = JsonDocument.Parse(await ok.Content.ReadAsStringAsync());
            Assert.Equal(7m, payload.RootElement.GetProperty("result").GetProperty("comparison").GetProperty("difference").GetDecimal());
            var assistant = payload.RootElement.GetProperty("assistantMessage").GetProperty("content").GetString();
            Assert.NotNull(assistant);
            Assert.Contains("\"difference\": 7", assistant);
            Assert.DoesNotContain("999", assistant);
        }
        await using (var database = isolated.CreateContext())
        {
            var stored = await new EfSamplingContextStore(database).ReadAsync(reader.Id, chat.Id, default);
            Assert.NotNull(stored);
            Assert.Equal(document.Id, stored.DocumentId);
            Assert.Equal(SamplingTableAnalyzerTests.Hash, stored.ContentHash);
            Assert.Equal(7m, stored.Result.GetProperty("comparison").GetProperty("difference").GetDecimal());
            Assert.Null(await new EfSamplingContextStore(database).ReadAsync(owner.Id, chat.Id, default));
        }
        using (var invalidUnit = await host.SendAsync(HttpMethod.Post, path, Body(SamplingTableAnalyzerTests.Request() with { ValueUnit = "г/т" })))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalidUnit.StatusCode);
            using var error = JsonDocument.Parse(await invalidUnit.Content.ReadAsStringAsync());
            Assert.Equal("sampling_validation_failed", error.RootElement.GetProperty("code").GetString());
            Assert.Contains("уточнить", error.RootElement.GetProperty("title").GetString());
        }
        using (var denied = await host.SendAsync(HttpMethod.Post, path, Body(SamplingTableAnalyzerTests.Request() with { DocumentId = outside.Id })))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        await Configure(version.AgentId, request with { AllowedTools = [] });
        using (var denied = await host.SendAsync(HttpMethod.Post, path, Body(SamplingTableAnalyzerTests.Request()))) Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        await Configure(version.AgentId, request);
        await using (var database = isolated.CreateContext()) await database.DocumentUserAccess.Where(row => row.DocumentId == document.Id && row.UserId == reader.Id).ExecuteDeleteAsync();
        using (var denied = await host.SendAsync(HttpMethod.Post, path, Body(SamplingTableAnalyzerTests.Request()))) Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [PostgreSqlFact]
    public async Task StoredSnapshotAnalysisRequiresLiveDocumentAclAndMatchingVersion()
    {
        await using var isolated = await Database.CreateAsync();
        var owner = new AppUser { Username = "sampling-owner", NormalizedUsername = "SAMPLING-OWNER", Role = "admin", PasswordHash = "fixture" };
        var reader = new AppUser { Username = "sampling-reader", NormalizedUsername = "SAMPLING-READER", Role = "user", PasswordHash = "fixture" };
        var outsider = new AppUser { Username = "sampling-outsider", NormalizedUsername = "SAMPLING-OUTSIDER", Role = "user", PasswordHash = "fixture" };
        var document = new Document
        {
            Id = SamplingTableAnalyzerTests.DocumentId,
            OwnerId = owner.Id,
            RelativePath = "samples.xlsx",
            ContentHash = SamplingTableAnalyzerTests.Hash,
            SpreadsheetData = JsonSerializer.Serialize(SamplingTableAnalyzerTests.Snapshot()),
            Users = [new() { UserId = reader.Id }]
        };
        await using (var database = isolated.CreateContext())
        {
            await database.Database.MigrateAsync(); database.Users.AddRange(owner, reader, outsider); database.Documents.Add(document); await database.SaveChangesAsync();
        }
        await using (var database = isolated.CreateContext())
        {
            var service = new SamplingAnalysisService(new EfDocumentCatalogStore(database), 3, 100000);
            var result = await service.AnalyzeAsync(reader.Id, SamplingTableAnalyzerTests.Request(), default);
            Assert.Equal(7m, result.Comparison!.Difference);
            Assert.Equal(document.Id, result.Comparison.FirstCell.DocumentId);
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => service.AnalyzeAsync(outsider.Id, SamplingTableAnalyzerTests.Request(), default));
            await Assert.ThrowsAsync<ArgumentException>(() => service.AnalyzeAsync(reader.Id, SamplingTableAnalyzerTests.Request() with { ContentHash = new string('b', 64) }, default));
            await Assert.ThrowsAsync<ArgumentException>(() => service.AnalyzeAsync(reader.Id, SamplingTableAnalyzerTests.Request() with { MaxRows = 4 }, default));
            var bounded = new SamplingAnalysisService(new EfDocumentCatalogStore(database), 3, 1);
            await Assert.ThrowsAsync<DocumentTooLargeException>(() => bounded.AnalyzeAsync(reader.Id, SamplingTableAnalyzerTests.Request(), default));
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => bounded.AnalyzeAsync(outsider.Id, SamplingTableAnalyzerTests.Request(), default));
        }
        await using (var database = isolated.CreateContext())
            await database.DocumentUserAccess.Where(item => item.DocumentId == document.Id && item.UserId == reader.Id).ExecuteDeleteAsync();
        await using (var database = isolated.CreateContext())
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new SamplingAnalysisService(new EfDocumentCatalogStore(database), 3, 100000)
                .AnalyzeAsync(reader.Id, SamplingTableAnalyzerTests.Request(), default));
    }
}
