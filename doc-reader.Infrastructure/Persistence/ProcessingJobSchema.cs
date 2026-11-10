using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

internal static class ProcessingJobSchema
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProcessingJobRefresh>(entity =>
        {
            entity.ToTable("processing_job_refreshes", table =>
            {
                table.HasCheckConstraint("CK_processing_job_refresh_input", "\"InputContentHash\" ~ '^[0-9a-f]{64}$'");
                table.HasCheckConstraint("CK_processing_job_refresh_output",
                    "(\"ContentHash\" IS NULL AND \"ExtractionKey\" IS NULL AND \"AccessVersion\" IS NULL) OR (\"ContentHash\" IS NOT NULL AND \"ExtractionKey\" IS NOT NULL AND \"AccessVersion\" IS NOT NULL AND \"ContentHash\" ~ '^[0-9a-f]{64}$' AND \"ExtractionKey\" ~ '^[0-9a-f]{64}$' AND \"AccessVersion\" > 0)");
            });
            entity.HasKey(item => item.JobId);
            entity.Property(item => item.InputContentHash).HasMaxLength(64).IsRequired();
            entity.Property(item => item.ContentHash).HasMaxLength(64);
            entity.Property(item => item.ExtractionKey).HasMaxLength(64);
            entity.HasOne<ProcessingJob>().WithOne().HasForeignKey<ProcessingJobRefresh>(item => item.JobId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<ProcessingJob>(entity =>
        {
            entity.ToTable("processing_jobs", table =>
            {
                table.HasCheckConstraint("CK_processing_jobs_kind", "\"Kind\" = 'document_indexing'");
                table.HasCheckConstraint("CK_processing_jobs_stage", "\"Stage\" IS NULL OR (\"Status\" = 'Processing' AND \"Stage\" IN ('Extracting','Chunking','Indexing'))");
                table.HasCheckConstraint("CK_processing_jobs_attempt", "(\"Attempt\" = 1 AND \"PreviousJobId\" IS NULL) OR (\"Attempt\" > 1 AND \"PreviousJobId\" IS NOT NULL)");
                table.HasCheckConstraint("CK_processing_jobs_snapshot", "\"ContentHash\" ~ '^[0-9a-f]{64}$' AND (\"ExtractionKey\" IS NULL OR \"ExtractionKey\" ~ '^[0-9a-f]{64}$') AND \"DocumentAccessVersion\" > 0");
                table.HasCheckConstraint("CK_processing_jobs_times", "(\"StartedAtUtc\" IS NULL OR \"StartedAtUtc\" >= \"CreatedAtUtc\") AND (\"FinishedAtUtc\" IS NULL OR \"FinishedAtUtc\" >= COALESCE(\"StartedAtUtc\", \"CreatedAtUtc\"))");
                table.HasCheckConstraint("CK_processing_jobs_failure", "\"Failure\" IS NULL OR \"Failure\" IN ('ExtractionFailed','NoReadableText','DocumentChanged','AccessRevoked','EmbeddingUnavailable','IndexUnavailable','ProcessingFailed','PossibleOcrRequired')");
                table.HasCheckConstraint("CK_processing_jobs_warnings", "\"Warnings\" <@ ARRAY['ExtractionWarning','MissingLocationMetadata','PossibleOcrRequired']::text[] AND array_position(\"Warnings\", NULL) IS NULL");
                table.HasCheckConstraint("CK_processing_jobs_state", """
                    ("Status" = 'Queued' AND "StartedAtUtc" IS NULL AND "FinishedAtUtc" IS NULL AND "ClaimToken" IS NULL AND "Failure" IS NULL AND "IndexedFragments" IS NULL AND cardinality("Warnings") = 0)
                    OR ("Status" = 'Processing' AND "StartedAtUtc" IS NOT NULL AND "FinishedAtUtc" IS NULL AND "ClaimToken" IS NOT NULL AND "Failure" IS NULL AND "IndexedFragments" IS NULL AND cardinality("Warnings") = 0)
                    OR ("Status" IN ('Succeeded','SucceededWithWarnings') AND "StartedAtUtc" IS NOT NULL AND "FinishedAtUtc" IS NOT NULL AND "ClaimToken" IS NOT NULL AND "Failure" IS NULL AND "IndexedFragments" >= 0 AND "IndexedFragments" IS NOT NULL
                        AND (("Status" = 'Succeeded' AND cardinality("Warnings") = 0) OR ("Status" = 'SucceededWithWarnings' AND cardinality("Warnings") > 0)))
                    OR ("Status" = 'Failed' AND "FinishedAtUtc" IS NOT NULL AND "Failure" IS NOT NULL AND "IndexedFragments" IS NULL AND cardinality("Warnings") = 0
                        AND (("StartedAtUtc" IS NULL AND "ClaimToken" IS NULL) OR ("StartedAtUtc" IS NOT NULL AND "ClaimToken" IS NOT NULL)))
                    """);
            });
            entity.HasKey(job => job.Id);
            entity.HasAlternateKey(job => new { job.DocumentId, job.Id });
            entity.HasIndex(job => new { job.DocumentId, job.Attempt }).IsUnique();
            entity.HasIndex(job => job.DocumentId).IsUnique().HasFilter("\"Status\" IN ('Queued','Processing')");
            entity.HasIndex(job => job.PreviousJobId).IsUnique().HasFilter("\"PreviousJobId\" IS NOT NULL");
            entity.HasIndex(job => new { job.Status, job.CreatedAtUtc, job.Id });
            entity.Property(job => job.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(job => job.Stage).HasConversion<string>().HasMaxLength(32);
            entity.Property(job => job.Failure).HasConversion<string>().HasMaxLength(32);
            entity.Property(job => job.Kind).HasMaxLength(32).IsRequired();
            entity.Property(job => job.ContentHash).HasMaxLength(64).IsRequired();
            entity.Property(job => job.ExtractionKey).HasMaxLength(64);
            entity.Property(job => job.Warnings).HasColumnType("text[]").IsRequired();
            entity.HasOne<Document>().WithMany().HasForeignKey(job => job.DocumentId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<KnowledgeSource>().WithMany().HasForeignKey(job => job.KnowledgeSourceId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<AppUser>().WithMany().HasForeignKey(job => job.RequestedByUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<ProcessingJob>().WithMany().HasForeignKey(job => new { job.DocumentId, job.PreviousJobId })
                .HasPrincipalKey(job => new { job.DocumentId, job.Id }).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<AuditUserAccess>(entity =>
        {
            entity.ToTable("audit_user_access");
            entity.HasKey(access => new { access.AuditEventId, access.UserId });
            entity.HasOne<AuditEvent>().WithMany().HasForeignKey(access => access.AuditEventId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<AppUser>().WithMany().HasForeignKey(access => access.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AuditGroupAccess>(entity =>
        {
            entity.ToTable("audit_group_access");
            entity.HasKey(access => new { access.AuditEventId, access.GroupId });
            entity.HasOne<AuditEvent>().WithMany().HasForeignKey(access => access.AuditEventId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<AppGroup>().WithMany().HasForeignKey(access => access.GroupId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AuditEvent>().HasIndex(entry => new { entry.EntityType, entry.EntityId, entry.OccurredAtUtc, entry.Id });
    }
}
