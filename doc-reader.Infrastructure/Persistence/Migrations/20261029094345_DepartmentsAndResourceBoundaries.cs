using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace doc_reader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DepartmentsAndResourceBoundaries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "department_shared_agents",
                columns: table => new
                {
                    AgentId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_department_shared_agents", x => x.AgentId);
                    table.ForeignKey(
                        name: "FK_department_shared_agents_agents_AgentId",
                        column: x => x.AgentId,
                        principalTable: "agents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "department_shared_documents",
                columns: table => new
                {
                    DocumentId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_department_shared_documents", x => x.DocumentId);
                    table.ForeignKey(
                        name: "FK_department_shared_documents_documents_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "documents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "department_shared_sources",
                columns: table => new
                {
                    KnowledgeSourceId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_department_shared_sources", x => x.KnowledgeSourceId);
                    table.ForeignKey(
                        name: "FK_department_shared_sources_knowledge_sources_KnowledgeSource~",
                        column: x => x.KnowledgeSourceId,
                        principalTable: "knowledge_sources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "departments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_departments", x => x.Id);
                    table.CheckConstraint("CK_departments_id", "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("CK_departments_name", "btrim(\"Name\") <> ''");
                });

            migrationBuilder.CreateTable(
                name: "agent_departments",
                columns: table => new
                {
                    AgentId = table.Column<Guid>(type: "uuid", nullable: false),
                    DepartmentId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agent_departments", x => new { x.AgentId, x.DepartmentId });
                    table.ForeignKey(
                        name: "FK_agent_departments_agents_AgentId",
                        column: x => x.AgentId,
                        principalTable: "agents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_agent_departments_departments_DepartmentId",
                        column: x => x.DepartmentId,
                        principalTable: "departments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "document_departments",
                columns: table => new
                {
                    DocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                    DepartmentId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_document_departments", x => new { x.DocumentId, x.DepartmentId });
                    table.ForeignKey(
                        name: "FK_document_departments_departments_DepartmentId",
                        column: x => x.DepartmentId,
                        principalTable: "departments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_document_departments_documents_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "documents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "knowledge_source_departments",
                columns: table => new
                {
                    KnowledgeSourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    DepartmentId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_knowledge_source_departments", x => new { x.KnowledgeSourceId, x.DepartmentId });
                    table.ForeignKey(
                        name: "FK_knowledge_source_departments_departments_DepartmentId",
                        column: x => x.DepartmentId,
                        principalTable: "departments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_knowledge_source_departments_knowledge_sources_KnowledgeSou~",
                        column: x => x.KnowledgeSourceId,
                        principalTable: "knowledge_sources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "user_departments",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    DepartmentId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_user_departments", x => new { x.UserId, x.DepartmentId });
                    table.ForeignKey(
                        name: "FK_user_departments_departments_DepartmentId",
                        column: x => x.DepartmentId,
                        principalTable: "departments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_user_departments_users_UserId",
                        column: x => x.UserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_agent_departments_DepartmentId",
                table: "agent_departments",
                column: "DepartmentId");

            migrationBuilder.CreateIndex(
                name: "IX_document_departments_DepartmentId",
                table: "document_departments",
                column: "DepartmentId");

            migrationBuilder.CreateIndex(
                name: "IX_knowledge_source_departments_DepartmentId",
                table: "knowledge_source_departments",
                column: "DepartmentId");

            migrationBuilder.CreateIndex(
                name: "IX_user_departments_DepartmentId",
                table: "user_departments",
                column: "DepartmentId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM departments)
                       OR EXISTS (SELECT 1 FROM department_shared_agents)
                       OR EXISTS (SELECT 1 FROM department_shared_sources)
                       OR EXISTS (SELECT 1 FROM department_shared_documents)
                    THEN RAISE EXCEPTION 'Department boundaries are configured; downgrade requires an explicit retention decision.' USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropTable(
                name: "agent_departments");

            migrationBuilder.DropTable(
                name: "department_shared_agents");

            migrationBuilder.DropTable(
                name: "department_shared_documents");

            migrationBuilder.DropTable(
                name: "department_shared_sources");

            migrationBuilder.DropTable(
                name: "document_departments");

            migrationBuilder.DropTable(
                name: "knowledge_source_departments");

            migrationBuilder.DropTable(
                name: "user_departments");

            migrationBuilder.DropTable(
                name: "departments");
        }
    }
}
