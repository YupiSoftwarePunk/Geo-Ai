using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace doc_reader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DocumentMetadataFragmentsAndSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExtractionKey",
                table: "documents",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FileName",
                table: "documents",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MediaType",
                table: "documents",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ModifiedAtUtc",
                table: "documents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SizeBytes",
                table: "documents",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "document_fragments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Ordinal = table.Column<int>(type: "integer", nullable: false),
                    Text = table.Column<string>(type: "text", nullable: false),
                    ContentHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ExtractionKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Page = table.Column<int>(type: "integer", nullable: true),
                    Section = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_document_fragments", x => x.Id);
                    table.CheckConstraint("CK_document_fragments_hash", "\"ContentHash\" ~ '^[0-9a-f]{64}$' AND \"ExtractionKey\" ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("CK_document_fragments_ordinal", "\"Ordinal\" >= 0");
                    table.CheckConstraint("CK_document_fragments_page", "\"Page\" IS NULL OR \"Page\" > 0");
                    table.CheckConstraint("CK_document_fragments_text", "btrim(\"Text\") <> ''");
                    table.ForeignKey(
                        name: "FK_document_fragments_documents_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "documents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "document_knowledge_sources",
                columns: table => new
                {
                    DocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                    KnowledgeSourceId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_document_knowledge_sources", x => new { x.DocumentId, x.KnowledgeSourceId });
                    table.ForeignKey(
                        name: "FK_document_knowledge_sources_documents_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "documents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_document_knowledge_sources_knowledge_sources_KnowledgeSourc~",
                        column: x => x.KnowledgeSourceId,
                        principalTable: "knowledge_sources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_documents_extraction",
                table: "documents",
                sql: "\"ExtractionKey\" IS NULL OR \"ExtractionKey\" ~ '^[0-9a-f]{64}$'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_documents_size",
                table: "documents",
                sql: "\"SizeBytes\" IS NULL OR \"SizeBytes\" >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_document_fragments_DocumentId_Ordinal",
                table: "document_fragments",
                columns: new[] { "DocumentId", "Ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_document_knowledge_sources_KnowledgeSourceId",
                table: "document_knowledge_sources",
                column: "KnowledgeSourceId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE documents, document_fragments, document_knowledge_sources IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM document_fragments) OR EXISTS (SELECT 1 FROM document_knowledge_sources)
                       OR EXISTS (SELECT 1 FROM documents WHERE "FileName" IS NOT NULL OR "MediaType" IS NOT NULL OR "SizeBytes" IS NOT NULL OR "ModifiedAtUtc" IS NOT NULL OR "ExtractionKey" IS NOT NULL)
                    THEN RAISE EXCEPTION 'Document metadata, fragments or source assignments exist. Restore an approved backup instead of discarding document data.' USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropTable(
                name: "document_fragments");

            migrationBuilder.DropTable(
                name: "document_knowledge_sources");

            migrationBuilder.DropCheckConstraint(
                name: "CK_documents_extraction",
                table: "documents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_documents_size",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "ExtractionKey",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "FileName",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "MediaType",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "ModifiedAtUtc",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "SizeBytes",
                table: "documents");
        }
    }
}
