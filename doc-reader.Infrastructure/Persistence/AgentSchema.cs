using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

internal static class AgentSchema
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Agent>(entity =>
        {
            entity.ToTable("agents", table => table.HasCheckConstraint("CK_agents_id", "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid"));
            entity.HasKey(agent => agent.Id);
            entity.HasMany(agent => agent.Versions).WithOne().HasForeignKey(version => version.AgentId).OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(agent => agent.Users).WithOne().HasForeignKey(access => access.AgentId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(agent => agent.Groups).WithOne().HasForeignKey(access => access.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AgentVersion>(entity =>
        {
            entity.ToTable("agent_versions", table =>
            {
                table.HasCheckConstraint("CK_agent_versions_number", "\"Number\" > 0");
                table.HasCheckConstraint("CK_agent_versions_status", "\"Status\" IN ('Draft', 'Active', 'Disabled')");
                table.HasCheckConstraint("CK_agent_versions_name", "btrim(\"Name\") <> ''");
                table.HasCheckConstraint("CK_agent_versions_model", "btrim(\"Model\") <> ''");
                table.HasCheckConstraint("CK_agent_versions_response_format", "btrim(\"ResponseFormat\") <> ''");
                table.HasCheckConstraint("CK_agent_versions_parameters", "(\"ContextTokens\" IS NULL OR \"ContextTokens\" > 0) AND (\"MaxOutputTokens\" IS NULL OR \"MaxOutputTokens\" > 0) AND (\"Temperature\" IS NULL OR (\"Temperature\" >= 0 AND \"Temperature\" < 'Infinity'::float8))");
            });
            entity.HasKey(version => version.Id);
            entity.Ignore(version => version.RequiresDocumentGrounding);
            entity.HasIndex(version => new { version.AgentId, version.Number }).IsUnique();
            entity.HasAlternateKey(version => new { version.AgentId, version.Id });
            entity.Property(version => version.Status).HasConversion<string>();
            entity.Property(version => version.Name).HasColumnType("text").IsRequired();
            entity.Property(version => version.Description).HasColumnType("text").IsRequired();
            entity.Property(version => version.SystemInstructions).HasColumnType("text").IsRequired();
            entity.Property(version => version.Model).HasColumnType("text").IsRequired();
            entity.Property(version => version.ResponseFormat).HasColumnType("text").IsRequired();
            entity.Property(version => version.AllowedTools).HasColumnType("text[]").IsRequired();
            entity.Property(version => version.UserIds).HasColumnType("uuid[]").IsRequired();
            entity.Property(version => version.GroupIds).HasColumnType("uuid[]").IsRequired();
            entity.HasOne<AppUser>().WithMany().HasForeignKey(version => version.UpdatedByUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(version => version.KnowledgeSources).WithOne().HasForeignKey(source => source.AgentVersionId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<AgentGroundingPolicy>(entity =>
        {
            entity.ToTable("agent_grounding_policies");
            entity.HasKey(policy => policy.AgentId);
            entity.HasOne<Agent>().WithMany().HasForeignKey(policy => policy.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AgentUserAccess>(entity =>
        {
            entity.ToTable("agent_user_access");
            entity.HasKey(access => new { access.AgentId, access.UserId });
            entity.HasOne<AppUser>().WithMany().HasForeignKey(access => access.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AgentGroupAccess>(entity =>
        {
            entity.ToTable("agent_group_access");
            entity.HasKey(access => new { access.AgentId, access.GroupId });
            entity.HasOne<AppGroup>().WithMany().HasForeignKey(access => access.GroupId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AgentVersionKnowledgeSource>(entity =>
        {
            entity.ToTable("agent_version_knowledge_sources");
            entity.HasKey(source => new { source.AgentVersionId, source.KnowledgeSourceId });
            entity.HasOne<KnowledgeSource>().WithMany().HasForeignKey(source => source.KnowledgeSourceId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<KnowledgeSource>(entity =>
        {
            entity.ToTable("knowledge_sources", table =>
            {
                table.HasCheckConstraint("CK_knowledge_sources_id", "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                table.HasCheckConstraint("CK_knowledge_sources_name", "btrim(\"Name\") <> ''");
                table.HasCheckConstraint("CK_knowledge_sources_version", "\"ChangeVersion\" > 0");
            });
            entity.HasKey(source => source.Id);
            entity.Property(source => source.Name).HasColumnType("text").IsRequired();
            entity.Property(source => source.Description).HasColumnType("text").IsRequired();
            entity.Property(source => source.ChangeVersion).IsConcurrencyToken();
            entity.HasOne<AppUser>().WithMany().HasForeignKey(source => source.UpdatedByUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(source => source.Users).WithOne().HasForeignKey(access => access.KnowledgeSourceId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(source => source.Groups).WithOne().HasForeignKey(access => access.KnowledgeSourceId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<KnowledgeSourceUserAccess>(entity =>
        {
            entity.ToTable("knowledge_source_user_access");
            entity.HasKey(access => new { access.KnowledgeSourceId, access.UserId });
            entity.HasOne<AppUser>().WithMany().HasForeignKey(access => access.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<KnowledgeSourceGroupAccess>(entity =>
        {
            entity.ToTable("knowledge_source_group_access");
            entity.HasKey(access => new { access.KnowledgeSourceId, access.GroupId });
            entity.HasOne<AppGroup>().WithMany().HasForeignKey(access => access.GroupId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
