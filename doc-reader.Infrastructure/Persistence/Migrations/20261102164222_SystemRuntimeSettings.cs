using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace doc_reader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SystemRuntimeSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DeadlineAtUtc",
                table: "processing_jobs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "system_settings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    MaxFileSizeBytes = table.Column<long>(type: "bigint", nullable: true),
                    ModelTimeoutSeconds = table.Column<int>(type: "integer", nullable: true),
                    MaxConcurrentJobs = table.Column<int>(type: "integer", nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_system_settings", x => x.Id);
                    table.CheckConstraint("CK_system_settings_singleton", "\"Id\" = 1");
                    table.CheckConstraint("CK_system_settings_values", "(\"MaxFileSizeBytes\" IS NULL OR \"MaxFileSizeBytes\" > 0) AND (\"ModelTimeoutSeconds\" IS NULL OR \"ModelTimeoutSeconds\" BETWEEN 1 AND 2147483) AND (\"MaxConcurrentJobs\" IS NULL OR \"MaxConcurrentJobs\" > 0) AND \"Revision\" > 0");
                });

            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION guard_processing_job_history() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE' THEN RAISE EXCEPTION 'Processing history cannot be deleted without an approved retention procedure.' USING ERRCODE = '23514'; END IF;
                    IF NEW IS NOT DISTINCT FROM OLD THEN RETURN NEW; END IF;
                    IF OLD."RequestedByUserId" IS NOT NULL AND NEW."RequestedByUserId" IS NULL
                       AND (to_jsonb(NEW) - 'RequestedByUserId') = (to_jsonb(OLD) - 'RequestedByUserId') THEN RETURN NEW; END IF;
                    IF (to_jsonb(NEW) - ARRAY['Status','StartedAtUtc','FinishedAtUtc','ClaimToken','Warnings','Failure','IndexedFragments','DeadlineAtUtc'])
                       IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['Status','StartedAtUtc','FinishedAtUtc','ClaimToken','Warnings','Failure','IndexedFragments','DeadlineAtUtc'])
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
                """);

            migrationBuilder.InsertData(
                table: "system_settings",
                columns: new[] { "Id", "MaxConcurrentJobs", "MaxFileSizeBytes", "ModelTimeoutSeconds", "Revision" },
                values: new object[] { 1, null, null, null, 1L });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                  IF EXISTS (SELECT 1 FROM system_settings WHERE "Revision" > 1)
                     OR EXISTS (SELECT 1 FROM processing_jobs WHERE "Status" = 'Processing' AND "DeadlineAtUtc" IS NOT NULL) THEN
                    RAISE EXCEPTION 'Cannot roll back changed settings or active processing deadlines' USING ERRCODE = '23514';
                  END IF;
                END $$;
                """);
            migrationBuilder.DropTable(
                name: "system_settings");

            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION guard_processing_job_history() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE' THEN RAISE EXCEPTION 'Processing history cannot be deleted without an approved retention procedure.' USING ERRCODE = '23514'; END IF;
                    IF NEW IS NOT DISTINCT FROM OLD THEN RETURN NEW; END IF;
                    IF OLD."RequestedByUserId" IS NOT NULL AND NEW."RequestedByUserId" IS NULL
                       AND (to_jsonb(NEW) - 'RequestedByUserId') = (to_jsonb(OLD) - 'RequestedByUserId') THEN RETURN NEW; END IF;
                    IF (to_jsonb(NEW) - ARRAY['Status','StartedAtUtc','FinishedAtUtc','ClaimToken','Warnings','Failure','IndexedFragments'])
                       IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['Status','StartedAtUtc','FinishedAtUtc','ClaimToken','Warnings','Failure','IndexedFragments'])
                       OR NOT ((OLD."Status" = 'Queued' AND NEW."Status" IN ('Processing','Failed'))
                           OR (OLD."Status" = 'Processing' AND NEW."Status" IN ('Succeeded','SucceededWithWarnings','Failed')))
                       OR (OLD."Status" = 'Processing' AND (NEW."ClaimToken" IS DISTINCT FROM OLD."ClaimToken" OR NEW."StartedAtUtc" IS DISTINCT FROM OLD."StartedAtUtc"))
                    THEN RAISE EXCEPTION 'Invalid processing transition or immutable snapshot change.' USING ERRCODE = '23514'; END IF;
                    RETURN NEW;
                END $$;
                """);

            migrationBuilder.DropColumn(
                name: "DeadlineAtUtc",
                table: "processing_jobs");
        }
    }
}
