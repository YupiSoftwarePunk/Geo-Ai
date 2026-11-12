using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace doc_reader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AgentDocumentGrounding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "agent_grounding_policies",
                columns: table => new
                {
                    AgentId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agent_grounding_policies", x => x.AgentId);
                    table.ForeignKey(
                        name: "FK_agent_grounding_policies_agents_AgentId",
                        column: x => x.AgentId,
                        principalTable: "agents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                  IF EXISTS (SELECT 1 FROM agent_grounding_policies) THEN
                    RAISE EXCEPTION 'Cannot remove document grounding while protected agents exist';
                  END IF;
                END $$;
                """);
            migrationBuilder.DropTable(
                name: "agent_grounding_policies");
        }
    }
}
