using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace doc_reader.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ChatDbContext))]
[Migration("20261114000100_DocumentSourceDeletions")]
public sealed class DocumentSourceDeletions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE document_source_deletions (
            "DocumentId" uuid PRIMARY KEY REFERENCES documents("Id") ON DELETE RESTRICT,
            "ActorId" uuid NOT NULL,
            "RequestId" text NOT NULL CHECK (length("RequestId") BETWEEN 1 AND 64),
            "RelativePath" text NOT NULL,
            "ContentHash" text NOT NULL CHECK ("ContentHash" ~ '^[0-9a-f]{64}$'),
            "CompletedAtUtc" timestamptz NULL
        );
        """);
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $$ BEGIN
            IF EXISTS (SELECT 1 FROM document_source_deletions) THEN
                RAISE EXCEPTION 'Cannot discard document source deletion history' USING ERRCODE = '23514';
            END IF;
        END $$;
        DROP TABLE document_source_deletions;
        """);
}
