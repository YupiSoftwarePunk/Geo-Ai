using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace doc_reader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SpreadsheetSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SpreadsheetData",
                table: "documents",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_documents_spreadsheet_data",
                table: "documents",
                sql: "\"SpreadsheetData\" IS NULL OR jsonb_typeof(\"SpreadsheetData\") = 'object'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM documents WHERE "SpreadsheetData" IS NOT NULL) THEN
                        RAISE EXCEPTION 'Cannot discard structured spreadsheet data' USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropCheckConstraint(
                name: "CK_documents_spreadsheet_data",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "SpreadsheetData",
                table: "documents");
        }
    }
}
