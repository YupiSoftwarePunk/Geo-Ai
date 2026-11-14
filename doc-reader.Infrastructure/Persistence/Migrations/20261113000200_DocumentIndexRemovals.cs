using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace doc_reader.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ChatDbContext))]
[Migration("20261113000200_DocumentIndexRemovals")]
public sealed class DocumentIndexRemovals : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE document_index_removals (
            "DocumentId" uuid PRIMARY KEY REFERENCES documents("Id") ON DELETE RESTRICT,
            "ActorId" uuid NOT NULL,
            "RequestId" text NOT NULL CHECK (length("RequestId") BETWEEN 1 AND 64)
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $$ BEGIN
            IF EXISTS (SELECT 1 FROM document_index_removals) THEN
                RAISE EXCEPTION 'Cannot discard pending index removals' USING ERRCODE = '23514';
            END IF;
        END $$;
        DROP TABLE document_index_removals;
        """);
}
