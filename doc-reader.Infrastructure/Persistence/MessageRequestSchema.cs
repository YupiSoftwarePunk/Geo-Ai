using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

internal static class MessageRequestSchema
{
    internal static void Configure(ModelBuilder model)
    {
        model.Entity<ChatMessageRequest>(entity =>
        {
            entity.ToTable("chat_message_requests", table =>
            {
                table.HasCheckConstraint("CK_message_requests_key", "\"Key\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                table.HasCheckConstraint("CK_message_requests_hash", "\"BodyHash\" ~ '^[0-9a-f]{64}$'");
                table.HasCheckConstraint("CK_message_requests_outcome", "(\"Status\" = 'Pending' AND \"AssistantMessageId\" IS NULL AND \"Failure\" IS NULL) OR " +
                    "(\"Status\" = 'Completed' AND \"Failure\" IS NULL) OR (\"Status\" = 'Failed' AND \"AssistantMessageId\" IS NULL AND \"Failure\" IS NOT NULL)");
                table.HasCheckConstraint("CK_message_requests_failure", "\"Failure\" IS NULL OR \"Failure\" IN (" +
                    string.Join(",", Enum.GetNames<MessageRequestFailure>().Select(name => "'" + name + "'")) + ")");
            });
            entity.HasKey(request => new { request.ChatId, request.Key });
            entity.Property(request => request.BodyHash).HasMaxLength(64).IsRequired();
            entity.Property(request => request.Status).HasConversion<string>().HasMaxLength(16);
            entity.Property(request => request.Failure).HasConversion<string>().HasMaxLength(32);
            entity.HasOne<Chat>().WithMany().HasForeignKey(request => request.ChatId).OnDelete(DeleteBehavior.Cascade);
            // Keep a consumed key even if a message is removed separately. A missing result cannot re-run inference.
            entity.HasOne<ChatMessage>().WithMany().HasForeignKey(request => request.AssistantMessageId).OnDelete(DeleteBehavior.SetNull);
        });
    }
}
