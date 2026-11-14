using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using doc_reader.Domain.Entities;
using doc_reader.Application.DTO.Administration;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresSchemaAcceptanceTests
{
    private const string Previous = "20261028113313_DocumentMetadataFragmentsAndSources";
    private static readonly DateTime Stamp = new(2026, 10, 28, 10, 0, 0, DateTimeKind.Utc);

    [PostgreSqlFact]
    public async Task EmptyDatabaseCanBeCreatedAndReusedFromIdempotentSql()
    {
        await using var isolated = await Database.CreateAsync();
        await using var database = isolated.CreateContext();
        Assert.Empty(await database.Database.GetAppliedMigrationsAsync());
        await ApplyPublishedSqlTwiceAsync(database);
        Assert.Equal(27, (await database.Database.GetAppliedMigrationsAsync()).Count());
        Assert.Equal(5, await database.Roles.CountAsync());
        await VerifyAsync(database, await CaptureAsync(database));
    }

    [PostgreSqlFact]
    public async Task FullSchemaUpgradeAndRepeatedSqlPreserveAllDomainData()
    {
        var phase = Environment.GetEnvironmentVariable("GEO_AI_SCHEMA_PHASE");
        if (phase is null)
        {
            await using var isolated = await Database.CreateAsync();
            await using var database = isolated.CreateContext();
            var expected = await PrepareAsync(database);
            await VerifyAsync(database, expected);
            return;
        }
        // Only smoke-schema.ps1 supplies these values. Never operate on a user's configured application database.
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(PostgreSqlFactAttribute.ConnectionVariable));
        var name = connection.Database ?? "";
        if (!name.StartsWith("geo_ai_acceptance_", StringComparison.Ordinal) || !Guid.TryParseExact(name["geo_ai_acceptance_".Length..], "N", out _))
            throw new InvalidOperationException("An isolated acceptance database is required.");
        var evidence = Path.GetFullPath(Environment.GetEnvironmentVariable("GEO_AI_SCHEMA_EVIDENCE") ?? throw new InvalidOperationException("Evidence path is required."));
        var resultRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../TestResults")) + Path.DirectorySeparatorChar;
        if (!evidence.StartsWith(resultRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
            !Path.GetFileName(evidence).StartsWith("be03-schema-", StringComparison.Ordinal)) throw new InvalidOperationException("Unexpected evidence path.");
        await using var context = new ChatDbContext(new DbContextOptionsBuilder<ChatDbContext>().UseNpgsql(connection.ConnectionString).Options);
        if (phase == "prepare")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(evidence)!);
            await File.WriteAllTextAsync(evidence, JsonSerializer.Serialize(await PrepareAsync(context), new JsonSerializerOptions { WriteIndented = true }));
        }
        else if (phase == "verify")
            await VerifyAsync(context, JsonSerializer.Deserialize<Evidence>(await File.ReadAllTextAsync(evidence))!);
        else throw new InvalidOperationException("Unknown acceptance phase.");
    }

    private static async Task<Evidence> PrepareAsync(ChatDbContext database)
    {
        Assert.Empty(await database.Database.GetAppliedMigrationsAsync());
        await database.GetService<IMigrator>().MigrateAsync(Previous);
        var admin = User("acceptance-admin", "admin");
        var reader = User("acceptance-reader", "user");
        var manager = User("acceptance-manager", "knowledge_admin");
        var head = User("acceptance-head", "department_head");
        var auditor = User("acceptance-auditor", "auditor");
        var group = new AppGroup { Name = "Приёмочная группа", Description = "Сохранить описание", CreatedAtUtc = Stamp };
        database.Users.AddRange(admin, reader, manager, head, auditor);
        database.Groups.Add(group);
        database.GroupMemberships.AddRange(new[] { reader, manager, head, auditor }.Select(user => new GroupMembership { GroupId = group.Id, UserId = user.Id, AddedAtUtc = Stamp }));
        database.AuthSessions.Add(new AuthSession { UserId = reader.Id, ExpiresAtUtc = Stamp.AddYears(1) });
        var source = new KnowledgeSource
        {
            Name = "Приёмочная область",
            Description = "Сохранить настройки источника",
            UpdatedByUserId = admin.Id,
            CreatedAtUtc = Stamp,
            UpdatedAtUtc = Stamp,
            Users = [new KnowledgeSourceUserAccess { UserId = manager.Id }],
            Groups = [new KnowledgeSourceGroupAccess { GroupId = group.Id }]
        };
        database.KnowledgeSources.Add(source);
        var hash = new string('a', 64); var key = new string('b', 64);
        var document = new Document
        {
            OwnerId = reader.Id,
            RelativePath = "acceptance/report.txt",
            ContentHash = hash,
            FileName = "report.txt",
            MediaType = "text/plain",
            SizeBytes = 128,
            ModifiedAtUtc = Stamp,
            CreatedAtUtc = Stamp,
            ExtractionKey = key,
            Users = [new DocumentUserAccess { UserId = head.Id }],
            Groups = [new DocumentGroupAccess { GroupId = group.Id }],
            KnowledgeSources = [new DocumentKnowledgeSource { KnowledgeSourceId = source.Id }],
            Fragments = [new DocumentFragment { Id = Guid.NewGuid(), Ordinal = 0, Text = "SYNTHETIC_ACCEPTANCE_FRAGMENT", ContentHash = hash, ExtractionKey = key, Page = 2, Section = "Раздел" }]
        };
        var agent = new Agent
        {
            CreatedAtUtc = Stamp,
            Users = [new AgentUserAccess { UserId = reader.Id }],
            Groups = [new AgentGroupAccess { GroupId = group.Id }]
        };
        var first = Version(agent.Id, admin.Id, 1, source.Id, reader.Id, group.Id);
        var second = Version(agent.Id, admin.Id, 2, source.Id, reader.Id, group.Id);
        second.Model = "configured-model-two"; second.Temperature = null; second.ContextTokens = null;
        agent.Versions = [first, second];
        database.Agents.Add(agent);
        var legacy = new Chat { UserId = reader.Id, Title = "Сохранить старый диалог", CreatedAtUtc = Stamp, UpdatedAtUtc = Stamp };
        var bound = new Chat { UserId = reader.Id, AgentId = agent.Id, AgentVersionId = first.Id, Title = "Закреплённая версия", CreatedAtUtc = Stamp, UpdatedAtUtc = Stamp };
        database.Chats.AddRange(legacy, bound);
        ChatMessage[] messages = [
            new ChatMessage
            {
                Id = 9007199254740993,
                ChatId = legacy.Id,
                Role = ChatMessageRole.Assistant,
                Content = "SYNTHETIC_SAVED_MESSAGE",
                Status = ChatMessageStatus.Completed,
                CreatedAtUtc = Stamp,
                UsedDocuments = true,
                Sources = [document.RelativePath],
                DocumentAccessTracked = true,
                DocumentReferences = [new MessageDocumentReference { DocumentId = document.Id }]
            },
            new ChatMessage { Id = 9007199254740994, ChatId = bound.Id, Role = ChatMessageRole.Assistant, Content = "SYNTHETIC_FAILED_MESSAGE", Error = "Сохранить безопасную ошибку", Status = ChatMessageStatus.Failed, CreatedAtUtc = Stamp }];
        var entry = new AuditEvent { ActorUserId = admin.Id, Action = "acceptance.setup", EntityType = "document", EntityId = document.Id.ToString(), OccurredAtUtc = Stamp, RequestId = "acceptance-setup", Changes = "{\"preserve\":true}" };
        database.AuditEvents.Add(entry);
        await database.SaveChangesAsync();
        await LegacyDocuments.InsertAsync(database, document);
        await LegacyChatMessages.InsertAsync(database, messages);
        await database.Roles.Where(role => role.Id == "user").ExecuteUpdateAsync(setters => setters.SetProperty(role => role.Description, "Сохранить изменённый справочник"));
        var legacyTables = Tables(database).Except(["agent_sampling_contexts", "agent_grounding_policies", "system_settings", "chat_message_requests", "processing_jobs", "processing_job_refreshes", "audit_user_access", "audit_group_access",
            "departments", "user_departments", "agent_departments", "knowledge_source_departments", "document_departments",
            "department_shared_agents", "department_shared_sources", "department_shared_documents"]).ToArray();
        var before = await DataDigestAsync(database, legacyTables, legacyShape: true);
        await database.Database.MigrateAsync();
        Assert.Equal(before, await DataDigestAsync(database, legacyTables, legacyShape: true));
        Assert.All(await database.ChatMessages.ToArrayAsync(), message => Assert.Empty(message.SourceFragments));
        var department = new Department { Name = "Сохранить подразделение" };
        database.Departments.Add(department);
        database.UserDepartments.Add(new UserDepartment { UserId = admin.Id, DepartmentId = department.Id });
        database.AgentDepartments.Add(new AgentDepartment { AgentId = agent.Id, DepartmentId = department.Id });
        database.KnowledgeSourceDepartments.Add(new KnowledgeSourceDepartment { KnowledgeSourceId = source.Id, DepartmentId = department.Id });
        database.DepartmentSharedDocuments.Add(new DepartmentSharedDocument { DocumentId = document.Id });
        var failed = new ProcessingJob
        {
            DocumentId = document.Id,
            KnowledgeSourceId = source.Id,
            RequestedByUserId = manager.Id,
            ContentHash = hash,
            ExtractionKey = key,
            DocumentAccessVersion = 1,
            CreatedAtUtc = Stamp,
            Status = ProcessingJobState.Failed,
            Failure = ProcessingFailure.IndexUnavailable,
            StartedAtUtc = Stamp,
            DeadlineAtUtc = Stamp.AddMinutes(10),
            FinishedAtUtc = Stamp.AddSeconds(1),
            ClaimToken = Guid.NewGuid()
        };
        database.ProcessingJobs.Add(failed);
        database.ProcessingJobs.Add(new ProcessingJob
        {
            DocumentId = document.Id,
            KnowledgeSourceId = source.Id,
            RequestedByUserId = manager.Id,
            ContentHash = hash,
            ExtractionKey = key,
            DocumentAccessVersion = 1,
            PreviousJobId = failed.Id,
            Attempt = 2,
            CreatedAtUtc = Stamp.AddSeconds(2)
        });
        database.AuditUserAccess.Add(new AuditUserAccess { AuditEventId = entry.Id, UserId = auditor.Id });
        database.AuditGroupAccess.Add(new AuditGroupAccess { AuditEventId = entry.Id, GroupId = group.Id });
        database.Set<ChatMessageRequest>().AddRange(
            new ChatMessageRequest { ChatId = legacy.Id, Key = Guid.NewGuid(), BodyHash = hash, Status = MessageRequestStatus.Completed, AssistantMessageId = 9007199254740993, CreatedAtUtc = Stamp },
            new ChatMessageRequest { ChatId = bound.Id, Key = Guid.NewGuid(), BodyHash = hash, Status = MessageRequestStatus.Pending, CreatedAtUtc = Stamp },
            new ChatMessageRequest { ChatId = bound.Id, Key = Guid.NewGuid(), BodyHash = key, Status = MessageRequestStatus.Failed, Failure = MessageRequestFailure.DeadlineExceeded, CreatedAtUtc = Stamp });
        await database.SaveChangesAsync();
        await new EfSystemAdministrationStore(database).SaveAsync(admin.Id, new SaveSystemSettingsRequest(1048576, 600, 2), "acceptance-settings", default);
        Assert.Equal(27, (await database.Database.GetAppliedMigrationsAsync()).Count());
        return await CaptureAsync(database);
    }

    private static async Task VerifyAsync(ChatDbContext database, Evidence expected)
    {
        Assert.Equal(expected, await CaptureAsync(database)); // Before touching migrations, including after a real restart/recreation.
        await database.Database.MigrateAsync();
        await database.Database.MigrateAsync();
        await ApplyPublishedSqlTwiceAsync(database);
        Assert.Equal(expected, await CaptureAsync(database));
        Assert.Empty(await database.Database.GetPendingMigrationsAsync());
        Assert.False(database.Database.HasPendingModelChanges());
        if (await database.Chats.AnyAsync())
        {
            Assert.Equal(9007199254740993, (await database.ChatMessages.AsNoTracking().SingleAsync(message => message.Status == ChatMessageStatus.Completed)).Id);
            var bound = await database.Chats.AsNoTracking().SingleAsync(chat => chat.AgentId != null);
            Assert.Equal(1, (await database.AgentVersions.SingleAsync(version => version.Id == bound.AgentVersionId)).Number);
            Assert.Equal(2, await database.ProcessingJobs.CountAsync());
            Assert.Equal(Stamp.AddMinutes(10), (await database.ProcessingJobs.SingleAsync(job => job.Status == ProcessingJobState.Failed)).DeadlineAtUtc);
            Assert.Equal(3, await database.Set<ChatMessageRequest>().CountAsync());
            var completed = await database.Set<ChatMessageRequest>().SingleAsync(request => request.Status == MessageRequestStatus.Completed);
            Assert.Equal(9007199254740993, completed.AssistantMessageId);
            Assert.Equal(MessageRequestFailure.DeadlineExceeded, (await database.Set<ChatMessageRequest>().SingleAsync(request => request.Status == MessageRequestStatus.Failed)).Failure);
            var settings = await database.Set<SystemSettings>().SingleAsync();
            Assert.Equal(1048576, settings.MaxFileSizeBytes);
            Assert.Equal(600, settings.ModelTimeoutSeconds);
            Assert.Equal(2, settings.MaxConcurrentJobs);
            Assert.Equal(2, settings.Revision);
            Assert.Single(await database.AuditUserAccess.ToArrayAsync());
            Assert.Single(await database.AuditGroupAccess.ToArrayAsync());
            Assert.Single(await database.Departments.ToArrayAsync());
            Assert.Single(await database.UserDepartments.ToArrayAsync());
            Assert.Single(await database.AgentDepartments.ToArrayAsync());
            Assert.Single(await database.KnowledgeSourceDepartments.ToArrayAsync());
            Assert.Single(await database.DepartmentSharedDocuments.ToArrayAsync());
        }
    }

    private static async Task ApplyPublishedSqlTwiceAsync(ChatDbContext database)
    {
        var sql = database.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);
        // Generated SQL contains literal braces (JSON defaults and regexes), not EF format placeholders.
        await database.Database.OpenConnectionAsync();
        await using var script = database.Database.GetDbConnection().CreateCommand();
        script.CommandText = sql;
        await script.ExecuteNonQueryAsync();
        await script.ExecuteNonQueryAsync();
    }

    private static string[] Tables(ChatDbContext database) => database.Model.GetEntityTypes().Select(entity => entity.GetTableName()!).Distinct().Order(StringComparer.Ordinal).ToArray();
    private sealed record Evidence(int Tables, int Migrations, string DataHash, string SchemaHash);

    private static async Task<Evidence> CaptureAsync(ChatDbContext database)
    {
        var tables = Tables(database);
        var migrationNames = string.Join('\n', await database.Database.GetAppliedMigrationsAsync());
        await database.Database.OpenConnectionAsync();
        await using var command = database.Database.GetDbConnection().CreateCommand();
        command.CommandText = """
            SELECT COALESCE(jsonb_agg(definition ORDER BY definition), '[]'::jsonb)::text FROM (
              SELECT 'constraint:' || conname || ':' || pg_get_constraintdef(oid) AS definition FROM pg_constraint WHERE connamespace = 'public'::regnamespace
              UNION ALL SELECT 'index:' || indexname || ':' || indexdef FROM pg_indexes WHERE schemaname = 'public'
              UNION ALL SELECT 'function:' || proname || ':' || pg_get_functiondef(oid) FROM pg_proc WHERE pronamespace = 'public'::regnamespace
              UNION ALL SELECT 'trigger:' || tgname || ':' || pg_get_triggerdef(oid) FROM pg_trigger WHERE NOT tgisinternal
            ) schema_objects
            """;
        var schema = (string)(await command.ExecuteScalarAsync())!;
        return new(tables.Length, (await database.Database.GetAppliedMigrationsAsync()).Count(),
            Hash(await DataDigestAsync(database, tables.Append("__EFMigrationsHistory")) + migrationNames), Hash(schema));
    }

    private static async Task<string> DataDigestAsync(ChatDbContext database, IEnumerable<string> tables, bool legacyShape = false)
    {
        await database.Database.OpenConnectionAsync();
        var output = new StringBuilder();
        foreach (var table in tables)
        {
            if (table.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_')) throw new InvalidOperationException("Unexpected mapped table name.");
            await using var command = database.Database.GetDbConnection().CreateCommand();
            var projection = legacyShape ? table switch
            {
                "chat_messages" => "to_jsonb(stored_row) - 'SourceFragments'",
                "documents" => "to_jsonb(stored_row) - 'Extraction' - 'SpreadsheetData' - 'VersionFamilyId'",
                "document_fragments" => "to_jsonb(stored_row) - 'Origin'",
                _ => "to_jsonb(stored_row)"
            } : "to_jsonb(stored_row)";
            command.CommandText = $"SELECT COALESCE(jsonb_agg(row_data ORDER BY row_data::text), '[]'::jsonb)::text FROM (SELECT {projection} AS row_data FROM \"{table}\" AS stored_row) ordered_rows";
            output.Append(table).Append(':').Append(Hash((string)(await command.ExecuteScalarAsync())!)).Append('\n');
        }
        return Hash(output.ToString());
    }

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static AppUser User(string name, string role) => new() { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role, PasswordHash = "SYNTHETIC_ACCEPTANCE_HASH", CreatedAtUtc = Stamp };
    private static AgentVersion Version(Guid agentId, Guid authorId, long number, Guid sourceId, Guid userId, Guid groupId) => new()
    {
        AgentId = agentId,
        Number = number,
        Name = "Приёмочный агент",
        Description = "Сохранить описание",
        Status = AgentState.Active,
        SystemInstructions = "SYNTHETIC_INSTRUCTIONS",
        Model = "configured-model-one",
        ContextTokens = 8192,
        Temperature = 0.25,
        MaxOutputTokens = 1024,
        AllowedTools = ["calculator"],
        ResponseFormat = "Вывод и источники",
        UserIds = [userId],
        GroupIds = [groupId],
        UpdatedByUserId = authorId,
        UpdatedAtUtc = Stamp,
        KnowledgeSources = [new AgentVersionKnowledgeSource { KnowledgeSourceId = sourceId }]
    };
}
