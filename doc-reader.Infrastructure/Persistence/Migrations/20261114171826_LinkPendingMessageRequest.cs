using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace doc_reader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LinkPendingMessageRequest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_message_requests_outcome",
                table: "chat_message_requests");

            migrationBuilder.AddCheckConstraint(
                name: "CK_message_requests_outcome",
                table: "chat_message_requests",
                sql: "(\"Status\" = 'Pending' AND \"Failure\" IS NULL) OR (\"Status\" = 'Completed' AND \"Failure\" IS NULL) OR (\"Status\" = 'Failed' AND \"AssistantMessageId\" IS NULL AND \"Failure\" IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_message_requests_outcome",
                table: "chat_message_requests");

            migrationBuilder.AddCheckConstraint(
                name: "CK_message_requests_outcome",
                table: "chat_message_requests",
                sql: "(\"Status\" = 'Pending' AND \"AssistantMessageId\" IS NULL AND \"Failure\" IS NULL) OR (\"Status\" = 'Completed' AND \"Failure\" IS NULL) OR (\"Status\" = 'Failed' AND \"AssistantMessageId\" IS NULL AND \"Failure\" IS NOT NULL)");
        }
    }
}
