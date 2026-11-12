using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace doc_reader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DocumentVersionFamilies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "VersionFamilyId",
                table: "documents",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_documents_VersionFamilyId",
                table: "documents",
                column: "VersionFamilyId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_documents_version_family",
                table: "documents",
                sql: "\"VersionFamilyId\" IS NULL OR \"VersionFamilyId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_documents_VersionFamilyId",
                table: "documents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_documents_version_family",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "VersionFamilyId",
                table: "documents");
        }
    }
}
