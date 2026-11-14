using doc_reader.Domain.Entities;
using doc_reader.Domain.Authorization;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

public sealed class ChatDbContext(DbContextOptions<ChatDbContext> options) : DbContext(options)
{
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.AddInterceptors(ChatSessionGuard.Instance);
    private static Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<T?> JsonMetadataComparer<T>() where T : class => new(
        (left, right) => System.Text.Json.JsonSerializer.Serialize(left, (System.Text.Json.JsonSerializerOptions?)null) == System.Text.Json.JsonSerializer.Serialize(right, (System.Text.Json.JsonSerializerOptions?)null),
        value => System.Text.Json.JsonSerializer.Serialize(value, (System.Text.Json.JsonSerializerOptions?)null).GetHashCode(),
        value => System.Text.Json.JsonSerializer.Deserialize<T>(System.Text.Json.JsonSerializer.Serialize(value, (System.Text.Json.JsonSerializerOptions?)null), (System.Text.Json.JsonSerializerOptions?)null));

    public DbSet<Department> Departments => Set<Department>();
    public DbSet<UserDepartment> UserDepartments => Set<UserDepartment>();
    public DbSet<AgentDepartment> AgentDepartments => Set<AgentDepartment>();
    public DbSet<KnowledgeSourceDepartment> KnowledgeSourceDepartments => Set<KnowledgeSourceDepartment>();
    public DbSet<DocumentDepartment> DocumentDepartments => Set<DocumentDepartment>();
    public DbSet<DepartmentSharedAgent> DepartmentSharedAgents => Set<DepartmentSharedAgent>();
    public DbSet<DepartmentSharedSource> DepartmentSharedSources => Set<DepartmentSharedSource>();
    public DbSet<DepartmentSharedDocument> DepartmentSharedDocuments => Set<DepartmentSharedDocument>();
    public DbSet<Chat> Chats => Set<Chat>();
    public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<AuthSession> AuthSessions => Set<AuthSession>();
    public DbSet<AppRole> Roles => Set<AppRole>();
    public DbSet<AppGroup> Groups => Set<AppGroup>();
    public DbSet<GroupMembership> GroupMemberships => Set<GroupMembership>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<DocumentFragment> DocumentFragments => Set<DocumentFragment>();
    public DbSet<DocumentKnowledgeSource> DocumentKnowledgeSources => Set<DocumentKnowledgeSource>();
    public DbSet<DocumentUserAccess> DocumentUserAccess => Set<DocumentUserAccess>();
    public DbSet<DocumentGroupAccess> DocumentGroupAccess => Set<DocumentGroupAccess>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<ProcessingJob> ProcessingJobs => Set<ProcessingJob>();
    public DbSet<ProcessingJobRefresh> ProcessingJobRefreshes => Set<ProcessingJobRefresh>();
    public DbSet<AuditUserAccess> AuditUserAccess => Set<AuditUserAccess>();
    public DbSet<AuditGroupAccess> AuditGroupAccess => Set<AuditGroupAccess>();
    public DbSet<Agent> Agents => Set<Agent>();
    public DbSet<AgentVersion> AgentVersions => Set<AgentVersion>();
    public DbSet<AgentUserAccess> AgentUserAccess => Set<AgentUserAccess>();
    public DbSet<AgentGroupAccess> AgentGroupAccess => Set<AgentGroupAccess>();
    public DbSet<KnowledgeSource> KnowledgeSources => Set<KnowledgeSource>();
    public DbSet<KnowledgeSourceUserAccess> KnowledgeSourceUserAccess => Set<KnowledgeSourceUserAccess>();
    public DbSet<KnowledgeSourceGroupAccess> KnowledgeSourceGroupAccess => Set<KnowledgeSourceGroupAccess>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SystemSettings>(entity =>
        {
            entity.ToTable("system_settings", table =>
            {
                table.HasCheckConstraint("CK_system_settings_singleton", "\"Id\" = 1");
                table.HasCheckConstraint("CK_system_settings_values", "(\"MaxFileSizeBytes\" IS NULL OR \"MaxFileSizeBytes\" > 0) AND (\"ModelTimeoutSeconds\" IS NULL OR \"ModelTimeoutSeconds\" BETWEEN 1 AND 2147483) AND (\"MaxConcurrentJobs\" IS NULL OR \"MaxConcurrentJobs\" > 0) AND \"Revision\" > 0");
            });
            entity.HasKey(settings => settings.Id); entity.Property(settings => settings.Id).ValueGeneratedNever();
            entity.HasData(new SystemSettings());
        });
        MessageRequestSchema.Configure(modelBuilder);
        AgentSchema.Configure(modelBuilder);
        modelBuilder.Entity<AgentSamplingContext>(entity =>
        {
            entity.ToTable("agent_sampling_contexts");
            entity.HasKey(item => item.ChatId);
            entity.Property(item => item.ContentHash).HasColumnType("text").IsRequired();
            entity.Property(item => item.Result).HasColumnType("jsonb").IsRequired();
            entity.HasOne<Chat>().WithMany().HasForeignKey(item => item.ChatId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Document>().WithMany().HasForeignKey(item => item.DocumentId).OnDelete(DeleteBehavior.Cascade);
        });
        ProcessingJobSchema.Configure(modelBuilder);
        DepartmentSchema.Configure(modelBuilder);
        var allowedRoles = "IN (" + string.Join(", ", SystemRoles.All.Select(role => "'" + role + "'")) + ")";
        modelBuilder.Entity<AppUser>(entity =>
        {
            entity.ToTable("users");
            entity.HasKey(user => user.Id);
            entity.Property(user => user.Username).HasMaxLength(100).IsRequired();
            entity.Property(user => user.NormalizedUsername).HasMaxLength(100).IsRequired();
            entity.HasIndex(user => user.NormalizedUsername).IsUnique();
            entity.Property(user => user.PasswordHash).IsRequired();
            entity.Property(user => user.Role).HasMaxLength(16).IsRequired();
            entity.ToTable(table => table.HasCheckConstraint("CK_users_role", "\"Role\" " + allowedRoles));
            entity.HasOne<AppRole>().WithMany().HasForeignKey(user => user.Role)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<AppRole>(entity =>
        {
            entity.ToTable("roles", table => table.HasCheckConstraint("CK_roles_id", "\"Id\" " + allowedRoles));
            entity.HasKey(role => role.Id);
            entity.Property(role => role.Id).HasMaxLength(16);
            entity.Property(role => role.Name).HasColumnType("text").IsRequired();
            entity.Property(role => role.Description).HasColumnType("text").IsRequired();
            entity.HasData(
                new AppRole { Id = "user", Name = "Пользователь", Description = "Пользователь платформы" },
                new AppRole { Id = SystemRoles.SystemAdmin, Name = "Администратор системы", Description = "Администратор платформы" },
                new AppRole { Id = SystemRoles.DepartmentHead, Name = "Руководитель подразделения", Description = "Доступ только к явно назначенным агентам и материалам подразделения" },
                new AppRole { Id = SystemRoles.KnowledgeAdmin, Name = "Администратор базы знаний", Description = "Управление назначенными источниками, индексацией и ошибками обработки" },
                new AppRole { Id = SystemRoles.Auditor, Name = "Аудитор", Description = "Чтение назначенного журнала событий без изменения конфигурации" });
        });
        modelBuilder.Entity<AppGroup>(entity =>
        {
            entity.ToTable("groups", table =>
            {
                table.HasCheckConstraint("CK_groups_id", "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                table.HasCheckConstraint("CK_groups_name", "btrim(\"Name\") <> ''");
            });
            entity.HasKey(group => group.Id);
            entity.Property(group => group.Name).HasColumnType("text").IsRequired();
            entity.Property(group => group.Description).HasColumnType("text").IsRequired();
        });
        modelBuilder.Entity<GroupMembership>(entity =>
        {
            entity.ToTable("group_memberships");
            entity.HasKey(membership => new { membership.GroupId, membership.UserId });
            entity.HasOne<AppGroup>().WithMany().HasForeignKey(membership => membership.GroupId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<AppUser>().WithMany().HasForeignKey(membership => membership.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AuthSession>(entity =>
        {
            entity.ToTable("auth_sessions");
            entity.HasKey(session => session.Id);
            entity.HasOne<AppUser>().WithMany().HasForeignKey(session => session.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(session => session.ExpiresAtUtc);
        });
        modelBuilder.Entity<Chat>(entity =>
        {
            entity.ToTable("chats");
            entity.HasKey(chat => chat.Id);
            entity.ToTable(table => table.HasCheckConstraint("CK_chats_agent_binding", "(\"AgentId\" IS NULL) = (\"AgentVersionId\" IS NULL)"));
            entity.HasOne<AgentVersion>().WithMany().HasForeignKey(chat => new { chat.AgentId, chat.AgentVersionId })
                .HasPrincipalKey(version => new { version.AgentId, version.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<AppUser>().WithMany().HasForeignKey(chat => chat.UserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(chat => chat.Title).HasMaxLength(200).IsRequired();
            entity.Property(chat => chat.CreatedAtUtc).IsRequired();
            entity.Property(chat => chat.UpdatedAtUtc).IsRequired();
            entity.HasIndex(chat => chat.UpdatedAtUtc);
            entity.HasMany(chat => chat.Messages)
                .WithOne(message => message.Chat)
                .HasForeignKey(message => message.ChatId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ChatMessage>(entity =>
        {
            entity.ToTable("chat_messages", table => table.HasCheckConstraint("CK_chat_messages_fragments_array", "jsonb_typeof(\"SourceFragments\") = 'array'"));
            entity.HasKey(message => message.Id);
            entity.Property(message => message.Id).UseIdentityByDefaultColumn();
            entity.Property(message => message.Role).HasConversion<string>().HasMaxLength(16).IsRequired();
            entity.Property(message => message.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            entity.Property(message => message.Content).HasColumnType("text").IsRequired();
            entity.Property(message => message.CreatedAtUtc).IsRequired();
            entity.Property(message => message.Sources).HasColumnType("text[]").IsRequired();
            entity.Property(message => message.SourceFragments)
                .HasConversion(value => System.Text.Json.JsonSerializer.Serialize(value, (System.Text.Json.JsonSerializerOptions?)null),
                    value => System.Text.Json.JsonSerializer.Deserialize<DocumentFragmentReference[]>(value, (System.Text.Json.JsonSerializerOptions?)null)!)
                .HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb").IsRequired()
                .Metadata.SetValueComparer(new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<DocumentFragmentReference[]>(
                    (left, right) => left!.SequenceEqual(right!),
                    value => value.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
                    value => value.ToArray()));
            entity.Property(message => message.Error).HasMaxLength(2000);
            entity.HasIndex(message => new { message.ChatId, message.Id });
            entity.HasMany(message => message.DocumentReferences).WithOne().HasForeignKey(reference => reference.MessageId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<Document>(entity =>
        {
            entity.ToTable("documents", table =>
            {
                table.HasCheckConstraint("CK_documents_hash", "\"ContentHash\" ~ '^[0-9a-f]{64}$'");
                table.HasCheckConstraint("CK_documents_version", "\"AccessVersion\" > 0");
                table.HasCheckConstraint("CK_documents_version_family", "\"VersionFamilyId\" IS NULL OR \"VersionFamilyId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                table.HasCheckConstraint("CK_documents_size", "\"SizeBytes\" IS NULL OR \"SizeBytes\" >= 0");
                table.HasCheckConstraint("CK_documents_extraction", "\"ExtractionKey\" IS NULL OR \"ExtractionKey\" ~ '^[0-9a-f]{64}$'");
                table.HasCheckConstraint("CK_documents_extraction_metadata", "\"Extraction\" IS NULL OR jsonb_typeof(\"Extraction\") = 'object'");
                table.HasCheckConstraint("CK_documents_spreadsheet_data", "\"SpreadsheetData\" IS NULL OR jsonb_typeof(\"SpreadsheetData\") = 'object'");
            });
            entity.HasKey(document => document.Id);
            entity.Property(document => document.RelativePath).HasColumnType("text").IsRequired();
            entity.HasIndex(document => document.RelativePath).IsUnique();
            entity.HasIndex(document => document.VersionFamilyId);
            entity.Property(document => document.ContentHash).HasMaxLength(64).IsRequired();
            entity.Property(document => document.AccessVersion).IsConcurrencyToken();
            entity.Property(document => document.SpreadsheetData).HasColumnType("jsonb");
            entity.Property(document => document.Extraction)
                .HasConversion(value => System.Text.Json.JsonSerializer.Serialize(value, (System.Text.Json.JsonSerializerOptions?)null),
                    value => System.Text.Json.JsonSerializer.Deserialize<DocumentExtractionMetadata>(value, (System.Text.Json.JsonSerializerOptions?)null))
                .HasColumnType("jsonb")
                .Metadata.SetValueComparer(JsonMetadataComparer<DocumentExtractionMetadata>());
            entity.HasMany(document => document.Fragments).WithOne().HasForeignKey(fragment => fragment.DocumentId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(document => document.KnowledgeSources).WithOne().HasForeignKey(source => source.DocumentId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<AppUser>().WithMany().HasForeignKey(document => document.OwnerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(document => document.Users).WithOne().HasForeignKey(access => access.DocumentId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(document => document.Groups).WithOne().HasForeignKey(access => access.DocumentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<DocumentUserAccess>(entity =>
        {
            entity.ToTable("document_user_access");
            entity.HasKey(access => new { access.DocumentId, access.UserId });
            entity.HasOne<AppUser>().WithMany().HasForeignKey(access => access.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<DocumentFragment>(entity =>
        {
            entity.ToTable("document_fragments", table =>
            {
                table.HasCheckConstraint("CK_document_fragments_ordinal", "\"Ordinal\" >= 0");
                table.HasCheckConstraint("CK_document_fragments_page", "\"Page\" IS NULL OR \"Page\" > 0");
                table.HasCheckConstraint("CK_document_fragments_text", "btrim(\"Text\") <> ''");
                table.HasCheckConstraint("CK_document_fragments_hash", "\"ContentHash\" ~ '^[0-9a-f]{64}$' AND \"ExtractionKey\" ~ '^[0-9a-f]{64}$'");
                table.HasCheckConstraint("CK_document_fragments_origin", "\"Origin\" IS NULL OR jsonb_typeof(\"Origin\") = 'object'");
            });
            entity.HasKey(fragment => fragment.Id);
            entity.HasIndex(fragment => new { fragment.DocumentId, fragment.Ordinal }).IsUnique();
            entity.Property(fragment => fragment.Text).HasColumnType("text").IsRequired();
            entity.Property(fragment => fragment.ContentHash).HasMaxLength(64).IsRequired();
            entity.Property(fragment => fragment.ExtractionKey).HasMaxLength(64).IsRequired();
            entity.Property(fragment => fragment.Origin)
                .HasConversion(value => System.Text.Json.JsonSerializer.Serialize(value, (System.Text.Json.JsonSerializerOptions?)null),
                    value => System.Text.Json.JsonSerializer.Deserialize<DocumentFragmentOrigin>(value, (System.Text.Json.JsonSerializerOptions?)null))
                .HasColumnType("jsonb")
                .Metadata.SetValueComparer(JsonMetadataComparer<DocumentFragmentOrigin>());
        });
        modelBuilder.Entity<DocumentKnowledgeSource>(entity =>
        {
            entity.ToTable("document_knowledge_sources");
            entity.HasKey(source => new { source.DocumentId, source.KnowledgeSourceId });
            entity.HasOne<KnowledgeSource>().WithMany().HasForeignKey(source => source.KnowledgeSourceId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<DocumentGroupAccess>(entity =>
        {
            entity.ToTable("document_group_access");
            entity.HasKey(access => new { access.DocumentId, access.GroupId });
            entity.HasOne<AppGroup>().WithMany().HasForeignKey(access => access.GroupId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<MessageDocumentReference>(entity =>
        {
            entity.ToTable("message_document_references");
            entity.HasKey(reference => new { reference.MessageId, reference.DocumentId });
            entity.HasOne<Document>().WithMany().HasForeignKey(reference => reference.DocumentId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<AuditEvent>(entity =>
        {
            entity.ToTable("audit_events");
            entity.HasKey(entry => entry.Id);
            entity.Property(entry => entry.Action).HasColumnType("text").IsRequired();
            entity.Property(entry => entry.EntityType).HasColumnType("text").IsRequired();
            entity.Property(entry => entry.EntityId).HasColumnType("text").IsRequired();
            entity.Property(entry => entry.RequestId).HasMaxLength(64);
            entity.Property(entry => entry.Changes).HasColumnType("jsonb");
            entity.HasIndex(entry => new { entry.OccurredAtUtc, entry.Id });
            entity.HasOne<AppUser>().WithMany().HasForeignKey(entry => entry.ActorUserId).OnDelete(DeleteBehavior.SetNull);
        });
    }
}
