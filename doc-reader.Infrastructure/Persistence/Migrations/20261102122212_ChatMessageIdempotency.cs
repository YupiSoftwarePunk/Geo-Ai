using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace doc_reader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChatMessageIdempotency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "chat_message_requests",
                columns: table => new
                {
                    ChatId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<Guid>(type: "uuid", nullable: false),
                    BodyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    AssistantMessageId = table.Column<long>(type: "bigint", nullable: true),
                    Failure = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_chat_message_requests", x => new { x.ChatId, x.Key });
                    table.CheckConstraint("CK_message_requests_failure", "\"Failure\" IS NULL OR \"Failure\" IN ('GenerationFailed','AccessDenied','NoReadableDocuments','ContextLimitExceeded','Overloaded','QueueTimeout','DeadlineExceeded','RuntimeTimeout','Unavailable','Interrupted','InProgress','Conflict','ResultUnavailable','ChatNotFound','NotFound')");
                    table.CheckConstraint("CK_message_requests_hash", "\"BodyHash\" ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("CK_message_requests_key", "\"Key\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("CK_message_requests_outcome", "(\"Status\" = 'Pending' AND \"AssistantMessageId\" IS NULL AND \"Failure\" IS NULL) OR (\"Status\" = 'Completed' AND \"Failure\" IS NULL) OR (\"Status\" = 'Failed' AND \"AssistantMessageId\" IS NULL AND \"Failure\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_chat_message_requests_chat_messages_AssistantMessageId",
                        column: x => x.AssistantMessageId,
                        principalTable: "chat_messages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_chat_message_requests_chats_ChatId",
                        column: x => x.ChatId,
                        principalTable: "chats",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_chat_message_requests_AssistantMessageId",
                table: "chat_message_requests",
                column: "AssistantMessageId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM chat_message_requests) THEN
                        RAISE EXCEPTION 'Cannot remove nonempty message request history; agree retention first.' USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropTable(
                name: "chat_message_requests");
        }
    }
}
