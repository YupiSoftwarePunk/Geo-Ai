using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace doc_reader.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ChatDbContext))]
[Migration("20261113000300_DocumentVersionBytes")]
public sealed class DocumentVersionBytes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE document_version_bytes (
            "DocumentId" uuid NOT NULL REFERENCES documents("Id") ON DELETE RESTRICT,
            "ContentHash" text NOT NULL CHECK ("ContentHash" ~ '^[0-9a-f]{64}$'),
            "Content" bytea NOT NULL,
            "CreatedAtUtc" timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
            PRIMARY KEY ("DocumentId", "ContentHash")
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $$ BEGIN
            IF EXISTS (SELECT 1 FROM document_version_bytes) THEN
                RAISE EXCEPTION 'Cannot discard archived document versions' USING ERRCODE = '23514';
            END IF;
        END $$;
        DROP TABLE document_version_bytes;
        """);
}
