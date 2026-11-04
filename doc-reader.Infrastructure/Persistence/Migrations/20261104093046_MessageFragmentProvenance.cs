using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace doc_reader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MessageFragmentProvenance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SourceFragments",
                table: "chat_messages",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'[]'::jsonb");

            migrationBuilder.AddCheckConstraint(
                name: "CK_chat_messages_fragments_array",
                table: "chat_messages",
                sql: "jsonb_typeof(\"SourceFragments\") = 'array'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM chat_messages WHERE "SourceFragments" <> '[]'::jsonb) THEN
                        RAISE EXCEPTION 'Cannot discard saved fragment provenance' USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropCheckConstraint(
                name: "CK_chat_messages_fragments_array",
                table: "chat_messages");

            migrationBuilder.DropColumn(
                name: "SourceFragments",
                table: "chat_messages");
        }
    }
}
