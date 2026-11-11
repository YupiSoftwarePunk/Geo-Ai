using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace doc_reader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProcessingJobRefreshes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "processing_job_refreshes",
                columns: table => new
                {
                    JobId = table.Column<Guid>(type: "uuid", nullable: false),
                    InputContentHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ContentHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ExtractionKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    AccessVersion = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_processing_job_refreshes", x => x.JobId);
                    table.CheckConstraint("CK_processing_job_refresh_input", "\"InputContentHash\" ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("CK_processing_job_refresh_output", "(\"ContentHash\" IS NULL AND \"ExtractionKey\" IS NULL AND \"AccessVersion\" IS NULL) OR (\"ContentHash\" IS NOT NULL AND \"ExtractionKey\" IS NOT NULL AND \"AccessVersion\" IS NOT NULL AND \"ContentHash\" ~ '^[0-9a-f]{64}$' AND \"ExtractionKey\" ~ '^[0-9a-f]{64}$' AND \"AccessVersion\" > 0)");
                    table.ForeignKey(
                        name: "FK_processing_job_refreshes_processing_jobs_JobId",
                        column: x => x.JobId,
                        principalTable: "processing_jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });
            migrationBuilder.Sql("""
                CREATE FUNCTION guard_processing_refresh_history() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        RAISE EXCEPTION 'Refresh history cannot be deleted.' USING ERRCODE = '23514';
                    END IF;
                    IF NEW IS NOT DISTINCT FROM OLD THEN RETURN NEW; END IF;
                    IF OLD."AccessVersion" IS NOT NULL OR NEW."AccessVersion" IS NULL
                       OR NEW."JobId" IS DISTINCT FROM OLD."JobId"
                       OR NEW."InputContentHash" IS DISTINCT FROM OLD."InputContentHash"
                       OR NOT EXISTS (SELECT 1 FROM processing_jobs WHERE "Id" = NEW."JobId" AND "Status" = 'Processing')
                    THEN RAISE EXCEPTION 'Invalid refresh result transition.' USING ERRCODE = '23514'; END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER processing_refresh_history BEFORE UPDATE OR DELETE ON processing_job_refreshes
                    FOR EACH ROW EXECUTE FUNCTION guard_processing_refresh_history();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM processing_job_refreshes) THEN
                        RAISE EXCEPTION 'Cannot discard persisted refresh history.' USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropTable(
                name: "processing_job_refreshes");
            migrationBuilder.Sql("DROP FUNCTION guard_processing_refresh_history();");
        }
    }
}
