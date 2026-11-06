using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace doc_reader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DocumentExtractionMetadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Extraction",
                table: "documents",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Origin",
                table: "document_fragments",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_documents_extraction_metadata",
                table: "documents",
                sql: "\"Extraction\" IS NULL OR jsonb_typeof(\"Extraction\") = 'object'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_document_fragments_origin",
                table: "document_fragments",
                sql: "\"Origin\" IS NULL OR jsonb_typeof(\"Origin\") = 'object'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM documents WHERE "Extraction" IS NOT NULL)
                       OR EXISTS (SELECT 1 FROM document_fragments WHERE "Origin" IS NOT NULL) THEN
                        RAISE EXCEPTION 'Cannot discard saved extraction metadata' USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropCheckConstraint(
                name: "CK_documents_extraction_metadata",
                table: "documents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_document_fragments_origin",
                table: "document_fragments");

            migrationBuilder.DropColumn(
                name: "Extraction",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "Origin",
                table: "document_fragments");
        }
    }
}
