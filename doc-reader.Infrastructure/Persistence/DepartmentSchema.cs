using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

internal static class DepartmentSchema
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Department>(entity =>
        {
            entity.ToTable("departments", table =>
            {
                table.HasCheckConstraint("CK_departments_id", "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                table.HasCheckConstraint("CK_departments_name", "btrim(\"Name\") <> ''");
            });
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Name).IsRequired();
        });
        modelBuilder.Entity<UserDepartment>(entity =>
        {
            entity.ToTable("user_departments");
            entity.HasKey(item => new { item.UserId, item.DepartmentId });
            entity.HasOne<AppUser>().WithMany().HasForeignKey(item => item.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Department>().WithMany().HasForeignKey(item => item.DepartmentId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<AgentDepartment>(entity =>
        {
            entity.ToTable("agent_departments");
            entity.HasKey(item => new { item.AgentId, item.DepartmentId });
            entity.HasOne<Agent>().WithMany().HasForeignKey(item => item.AgentId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Department>().WithMany().HasForeignKey(item => item.DepartmentId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<KnowledgeSourceDepartment>(entity =>
        {
            entity.ToTable("knowledge_source_departments");
            entity.HasKey(item => new { item.KnowledgeSourceId, item.DepartmentId });
            entity.HasOne<KnowledgeSource>().WithMany().HasForeignKey(item => item.KnowledgeSourceId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Department>().WithMany().HasForeignKey(item => item.DepartmentId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<DocumentDepartment>(entity =>
        {
            entity.ToTable("document_departments");
            entity.HasKey(item => new { item.DocumentId, item.DepartmentId });
            entity.HasOne<Document>().WithMany().HasForeignKey(item => item.DocumentId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Department>().WithMany().HasForeignKey(item => item.DepartmentId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<DepartmentSharedAgent>(entity =>
        {
            entity.ToTable("department_shared_agents");
            entity.HasKey(item => item.AgentId);
            entity.HasOne<Agent>().WithMany().HasForeignKey(item => item.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<DepartmentSharedSource>(entity =>
        {
            entity.ToTable("department_shared_sources");
            entity.HasKey(item => item.KnowledgeSourceId);
            entity.HasOne<KnowledgeSource>().WithMany().HasForeignKey(item => item.KnowledgeSourceId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<DepartmentSharedDocument>(entity =>
        {
            entity.ToTable("department_shared_documents");
            entity.HasKey(item => item.DocumentId);
            entity.HasOne<Document>().WithMany().HasForeignKey(item => item.DocumentId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
