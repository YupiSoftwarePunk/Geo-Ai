using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace doc_reader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProcessingJobStages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Stage",
                table: "processing_jobs",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_processing_jobs_stage",
                table: "processing_jobs",
                sql: "\"Stage\" IS NULL OR (\"Status\" = 'Processing' AND \"Stage\" IN ('Extracting','Chunking','Indexing'))");
            UpdateGuard(migrationBuilder, true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            UpdateGuard(migrationBuilder, false);
            migrationBuilder.DropCheckConstraint(
                name: "CK_processing_jobs_stage",
                table: "processing_jobs");

            migrationBuilder.DropColumn(
                name: "Stage",
                table: "processing_jobs");
        }

        private static void UpdateGuard(MigrationBuilder migrationBuilder, bool stagesEnabled)
        {
            var stageOnly = stagesEnabled
                ? "IF OLD.\"Status\" = 'Processing' AND NEW.\"Status\" = 'Processing' AND (to_jsonb(NEW) - 'Stage') = (to_jsonb(OLD) - 'Stage') THEN RETURN NEW; END IF;"
                : "";
            var stageField = stagesEnabled ? ",'Stage'" : "";
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION guard_processing_job_history() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE' THEN RAISE EXCEPTION 'Processing history cannot be deleted without an approved retention procedure.' USING ERRCODE = '23514'; END IF;
                    IF NEW IS NOT DISTINCT FROM OLD THEN RETURN NEW; END IF;
                    IF OLD."RequestedByUserId" IS NOT NULL AND NEW."RequestedByUserId" IS NULL
                       AND (to_jsonb(NEW) - 'RequestedByUserId') = (to_jsonb(OLD) - 'RequestedByUserId') THEN RETURN NEW; END IF;
                    __STAGE_ONLY__
                    IF (to_jsonb(NEW) - ARRAY['Status','StartedAtUtc','FinishedAtUtc','ClaimToken','Warnings','Failure','IndexedFragments','DeadlineAtUtc'__STAGE_FIELD__])
                       IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['Status','StartedAtUtc','FinishedAtUtc','ClaimToken','Warnings','Failure','IndexedFragments','DeadlineAtUtc'__STAGE_FIELD__])
                       OR NOT ((OLD."Status" = 'Queued' AND NEW."Status" IN ('Processing','Failed'))
                           OR (OLD."Status" = 'Processing' AND NEW."Status" IN ('Succeeded','SucceededWithWarnings','Failed')))
                       OR (OLD."Status" = 'Processing' AND (NEW."ClaimToken" IS DISTINCT FROM OLD."ClaimToken" OR NEW."StartedAtUtc" IS DISTINCT FROM OLD."StartedAtUtc"))
                       OR (NEW."DeadlineAtUtc" IS DISTINCT FROM OLD."DeadlineAtUtc"
                           AND NOT (OLD."Status" = 'Queued' AND NEW."Status" = 'Processing'
                               AND OLD."DeadlineAtUtc" IS NULL AND NEW."DeadlineAtUtc" IS NOT NULL
                               AND NEW."DeadlineAtUtc" > NEW."StartedAtUtc"))
                    THEN RAISE EXCEPTION 'Invalid processing transition or immutable snapshot change.' USING ERRCODE = '23514'; END IF;
                    RETURN NEW;
                END $$;
                """.Replace("__STAGE_ONLY__", stageOnly).Replace("__STAGE_FIELD__", stageField));
        }
    }
}
