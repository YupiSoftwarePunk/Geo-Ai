using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace doc_reader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChatAgentVersionBinding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AgentId",
                table: "chats",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AgentVersionId",
                table: "chats",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_chats_AgentId_AgentVersionId",
                table: "chats",
                columns: new[] { "AgentId", "AgentVersionId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_chats_agent_binding",
                table: "chats",
                sql: "(\"AgentId\" IS NULL) = (\"AgentVersionId\" IS NULL)");

            migrationBuilder.AddForeignKey(
                name: "FK_chats_agent_versions_AgentId_AgentVersionId",
                table: "chats",
                columns: new[] { "AgentId", "AgentVersionId" },
                principalTable: "agent_versions",
                principalColumns: new[] { "AgentId", "Id" },
                onDelete: ReferentialAction.Restrict);
            migrationBuilder.Sql("""
                CREATE FUNCTION prevent_chat_agent_rebinding() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW."AgentId" IS DISTINCT FROM OLD."AgentId" OR NEW."AgentVersionId" IS DISTINCT FROM OLD."AgentVersionId"
                    THEN RAISE EXCEPTION 'The agent configuration binding of an existing chat cannot be changed.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER chats_agent_binding_immutable BEFORE UPDATE OF "AgentId", "AgentVersionId" ON chats
                    FOR EACH ROW EXECUTE FUNCTION prevent_chat_agent_rebinding();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE chats IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM chats WHERE "AgentId" IS NOT NULL OR "AgentVersionId" IS NOT NULL)
                    THEN RAISE EXCEPTION 'Agent-bound chats exist. Restore an approved backup instead of dropping their configuration bindings.' USING ERRCODE = '23514';
                    END IF;
                END $$;
                DROP TRIGGER chats_agent_binding_immutable ON chats;
                DROP FUNCTION prevent_chat_agent_rebinding();
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_chats_agent_versions_AgentId_AgentVersionId",
                table: "chats");

            migrationBuilder.DropIndex(
                name: "IX_chats_AgentId_AgentVersionId",
                table: "chats");

            migrationBuilder.DropCheckConstraint(
                name: "CK_chats_agent_binding",
                table: "chats");

            migrationBuilder.DropColumn(
                name: "AgentId",
                table: "chats");

            migrationBuilder.DropColumn(
                name: "AgentVersionId",
                table: "chats");
        }
    }
}
