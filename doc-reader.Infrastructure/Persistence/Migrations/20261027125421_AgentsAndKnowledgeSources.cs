using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace doc_reader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AgentsAndKnowledgeSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "agents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agents", x => x.Id);
                    table.CheckConstraint("CK_agents_id", "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                });

            migrationBuilder.CreateTable(
                name: "knowledge_sources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    ChangeVersion = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_knowledge_sources", x => x.Id);
                    table.CheckConstraint("CK_knowledge_sources_id", "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("CK_knowledge_sources_name", "btrim(\"Name\") <> ''");
                    table.CheckConstraint("CK_knowledge_sources_version", "\"ChangeVersion\" > 0");
                    table.ForeignKey(
                        name: "FK_knowledge_sources_users_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "agent_group_access",
                columns: table => new
                {
                    AgentId = table.Column<Guid>(type: "uuid", nullable: false),
                    GroupId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agent_group_access", x => new { x.AgentId, x.GroupId });
                    table.ForeignKey(
                        name: "FK_agent_group_access_agents_AgentId",
                        column: x => x.AgentId,
                        principalTable: "agents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_agent_group_access_groups_GroupId",
                        column: x => x.GroupId,
                        principalTable: "groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "agent_user_access",
                columns: table => new
                {
                    AgentId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agent_user_access", x => new { x.AgentId, x.UserId });
                    table.ForeignKey(
                        name: "FK_agent_user_access_agents_AgentId",
                        column: x => x.AgentId,
                        principalTable: "agents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_agent_user_access_users_UserId",
                        column: x => x.UserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "agent_versions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AgentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<long>(type: "bigint", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    SystemInstructions = table.Column<string>(type: "text", nullable: false),
                    Model = table.Column<string>(type: "text", nullable: false),
                    ContextTokens = table.Column<int>(type: "integer", nullable: true),
                    Temperature = table.Column<double>(type: "double precision", nullable: true),
                    MaxOutputTokens = table.Column<int>(type: "integer", nullable: true),
                    AllowedTools = table.Column<string[]>(type: "text[]", nullable: false),
                    ResponseFormat = table.Column<string>(type: "text", nullable: false),
                    UserIds = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    GroupIds = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agent_versions", x => x.Id);
                    table.UniqueConstraint("AK_agent_versions_AgentId_Id", x => new { x.AgentId, x.Id });
                    table.CheckConstraint("CK_agent_versions_model", "btrim(\"Model\") <> ''");
                    table.CheckConstraint("CK_agent_versions_name", "btrim(\"Name\") <> ''");
                    table.CheckConstraint("CK_agent_versions_number", "\"Number\" > 0");
                    table.CheckConstraint("CK_agent_versions_parameters", "(\"ContextTokens\" IS NULL OR \"ContextTokens\" > 0) AND (\"MaxOutputTokens\" IS NULL OR \"MaxOutputTokens\" > 0) AND (\"Temperature\" IS NULL OR (\"Temperature\" >= 0 AND \"Temperature\" < 'Infinity'::float8))");
                    table.CheckConstraint("CK_agent_versions_response_format", "btrim(\"ResponseFormat\") <> ''");
                    table.CheckConstraint("CK_agent_versions_status", "\"Status\" IN ('Draft', 'Active', 'Disabled')");
                    table.ForeignKey(
                        name: "FK_agent_versions_agents_AgentId",
                        column: x => x.AgentId,
                        principalTable: "agents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_agent_versions_users_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "knowledge_source_group_access",
                columns: table => new
                {
                    KnowledgeSourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    GroupId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_knowledge_source_group_access", x => new { x.KnowledgeSourceId, x.GroupId });
                    table.ForeignKey(
                        name: "FK_knowledge_source_group_access_groups_GroupId",
                        column: x => x.GroupId,
                        principalTable: "groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_knowledge_source_group_access_knowledge_sources_KnowledgeSo~",
                        column: x => x.KnowledgeSourceId,
                        principalTable: "knowledge_sources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "knowledge_source_user_access",
                columns: table => new
                {
                    KnowledgeSourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_knowledge_source_user_access", x => new { x.KnowledgeSourceId, x.UserId });
                    table.ForeignKey(
                        name: "FK_knowledge_source_user_access_knowledge_sources_KnowledgeSou~",
                        column: x => x.KnowledgeSourceId,
                        principalTable: "knowledge_sources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_knowledge_source_user_access_users_UserId",
                        column: x => x.UserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "agent_version_knowledge_sources",
                columns: table => new
                {
                    AgentVersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    KnowledgeSourceId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agent_version_knowledge_sources", x => new { x.AgentVersionId, x.KnowledgeSourceId });
                    table.ForeignKey(
                        name: "FK_agent_version_knowledge_sources_agent_versions_AgentVersion~",
                        column: x => x.AgentVersionId,
                        principalTable: "agent_versions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_agent_version_knowledge_sources_knowledge_sources_Knowledge~",
                        column: x => x.KnowledgeSourceId,
                        principalTable: "knowledge_sources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_agent_group_access_GroupId",
                table: "agent_group_access",
                column: "GroupId");

            migrationBuilder.CreateIndex(
                name: "IX_agent_user_access_UserId",
                table: "agent_user_access",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_agent_version_knowledge_sources_KnowledgeSourceId",
                table: "agent_version_knowledge_sources",
                column: "KnowledgeSourceId");

            migrationBuilder.CreateIndex(
                name: "IX_agent_versions_AgentId_Number",
                table: "agent_versions",
                columns: new[] { "AgentId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_agent_versions_UpdatedByUserId",
                table: "agent_versions",
                column: "UpdatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_knowledge_source_group_access_GroupId",
                table: "knowledge_source_group_access",
                column: "GroupId");

            migrationBuilder.CreateIndex(
                name: "IX_knowledge_source_user_access_UserId",
                table: "knowledge_source_user_access",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_knowledge_sources_UpdatedByUserId",
                table: "knowledge_sources",
                column: "UpdatedByUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE agents, agent_versions, knowledge_sources, audit_events IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM agents) OR EXISTS (SELECT 1 FROM knowledge_sources)
                       OR EXISTS (SELECT 1 FROM audit_events WHERE "EntityType" IN ('agent', 'knowledge_source'))
                    THEN RAISE EXCEPTION 'Agent or knowledge source configuration exists. Restore an approved backup instead of dropping configuration history.' USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropTable(
                name: "agent_group_access");

            migrationBuilder.DropTable(
                name: "agent_user_access");

            migrationBuilder.DropTable(
                name: "agent_version_knowledge_sources");

            migrationBuilder.DropTable(
                name: "knowledge_source_group_access");

            migrationBuilder.DropTable(
                name: "knowledge_source_user_access");

            migrationBuilder.DropTable(
                name: "agent_versions");

            migrationBuilder.DropTable(
                name: "knowledge_sources");

            migrationBuilder.DropTable(
                name: "agents");
        }
    }
}
