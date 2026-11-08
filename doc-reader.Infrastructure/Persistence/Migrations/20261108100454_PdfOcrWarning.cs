using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace doc_reader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PdfOcrWarning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(name: "CK_processing_jobs_failure", table: "processing_jobs");
            migrationBuilder.AddCheckConstraint(name: "CK_processing_jobs_failure", table: "processing_jobs",
                sql: "\"Failure\" IS NULL OR \"Failure\" IN ('ExtractionFailed','NoReadableText','DocumentChanged','AccessRevoked','EmbeddingUnavailable','IndexUnavailable','ProcessingFailed','PossibleOcrRequired')");
            migrationBuilder.DropCheckConstraint(
                name: "CK_processing_jobs_warnings",
                table: "processing_jobs");

            migrationBuilder.AddCheckConstraint(
                name: "CK_processing_jobs_warnings",
                table: "processing_jobs",
                sql: "\"Warnings\" <@ ARRAY['ExtractionWarning','MissingLocationMetadata','PossibleOcrRequired']::text[] AND array_position(\"Warnings\", NULL) IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM processing_jobs WHERE 'PossibleOcrRequired' = ANY("Warnings") OR "Failure" = 'PossibleOcrRequired') THEN
                        RAISE EXCEPTION 'Cannot discard OCR warnings from processing jobs' USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropCheckConstraint(name: "CK_processing_jobs_failure", table: "processing_jobs");
            migrationBuilder.AddCheckConstraint(name: "CK_processing_jobs_failure", table: "processing_jobs",
                sql: "\"Failure\" IS NULL OR \"Failure\" IN ('ExtractionFailed','NoReadableText','DocumentChanged','AccessRevoked','EmbeddingUnavailable','IndexUnavailable','ProcessingFailed')");
            migrationBuilder.DropCheckConstraint(
                name: "CK_processing_jobs_warnings",
                table: "processing_jobs");

            migrationBuilder.AddCheckConstraint(
                name: "CK_processing_jobs_warnings",
                table: "processing_jobs",
                sql: "\"Warnings\" <@ ARRAY['ExtractionWarning','MissingLocationMetadata']::text[] AND array_position(\"Warnings\", NULL) IS NULL");
        }
    }
}
