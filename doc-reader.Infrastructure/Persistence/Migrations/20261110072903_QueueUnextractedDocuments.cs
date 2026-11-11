using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace doc_reader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class QueueUnextractedDocuments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_processing_jobs_snapshot",
                table: "processing_jobs");

            migrationBuilder.AlterColumn<string>(
                name: "ExtractionKey",
                table: "processing_jobs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(64)",
                oldMaxLength: 64);

            migrationBuilder.AddCheckConstraint(
                name: "CK_processing_jobs_snapshot",
                table: "processing_jobs",
                sql: "\"ContentHash\" ~ '^[0-9a-f]{64}$' AND (\"ExtractionKey\" IS NULL OR \"ExtractionKey\" ~ '^[0-9a-f]{64}$') AND \"DocumentAccessVersion\" > 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM processing_jobs WHERE "ExtractionKey" IS NULL) THEN
                        RAISE EXCEPTION 'Cannot discard unextracted job history.' USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropCheckConstraint(
                name: "CK_processing_jobs_snapshot",
                table: "processing_jobs");

            migrationBuilder.AlterColumn<string>(
                name: "ExtractionKey",
                table: "processing_jobs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(64)",
                oldMaxLength: 64,
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_processing_jobs_snapshot",
                table: "processing_jobs",
                sql: "\"ContentHash\" ~ '^[0-9a-f]{64}$' AND \"ExtractionKey\" ~ '^[0-9a-f]{64}$' AND \"DocumentAccessVersion\" > 0");
        }
    }
}
