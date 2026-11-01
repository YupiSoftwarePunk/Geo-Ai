using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace doc_reader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SpecificationRolesAndAccess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_users_role",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "CK_roles_id",
                table: "roles");

            migrationBuilder.UpdateData(
                table: "roles",
                keyColumn: "Id",
                keyValue: "admin",
                column: "Name",
                value: "Администратор системы");

            migrationBuilder.InsertData(
                table: "roles",
                columns: new[] { "Id", "Description", "Name" },
                values: new object[,]
                {
                    { "auditor", "Чтение назначенного журнала событий без изменения конфигурации", "Аудитор" },
                    { "department_head", "Доступ только к явно назначенным агентам и материалам подразделения", "Руководитель подразделения" },
                    { "knowledge_admin", "Управление назначенными источниками, индексацией и ошибками обработки", "Администратор базы знаний" }
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_users_role",
                table: "users",
                sql: "\"Role\" IN ('user', 'department_head', 'knowledge_admin', 'admin', 'auditor')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_roles_id",
                table: "roles",
                sql: "\"Id\" IN ('user', 'department_head', 'knowledge_admin', 'admin', 'auditor')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_users_role",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "CK_roles_id",
                table: "roles");

            migrationBuilder.DeleteData(
                table: "roles",
                keyColumn: "Id",
                keyValue: "auditor");

            migrationBuilder.DeleteData(
                table: "roles",
                keyColumn: "Id",
                keyValue: "department_head");

            migrationBuilder.DeleteData(
                table: "roles",
                keyColumn: "Id",
                keyValue: "knowledge_admin");

            migrationBuilder.UpdateData(
                table: "roles",
                keyColumn: "Id",
                keyValue: "admin",
                column: "Name",
                value: "Администратор");

            migrationBuilder.AddCheckConstraint(
                name: "CK_users_role",
                table: "users",
                sql: "\"Role\" IN ('user', 'admin')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_roles_id",
                table: "roles",
                sql: "\"Id\" IN ('user', 'admin')");
        }
    }
}
