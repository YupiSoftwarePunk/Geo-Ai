using doc_reader.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Data;

public sealed class ChatDbContext(DbContextOptions<ChatDbContext> options) : DbContext(options)
{
    public DbSet<Chat> Chats => Set<Chat>();
    public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Chat>(entity =>
        {
            entity.ToTable("chats");
            entity.HasKey(chat => chat.Id);
            entity.Property(chat => chat.Title).HasMaxLength(200).IsRequired();
            entity.Property(chat => chat.CreatedAtUtc).IsRequired();
            entity.Property(chat => chat.UpdatedAtUtc).IsRequired();
            entity.HasIndex(chat => chat.UpdatedAtUtc);
            entity.HasMany(chat => chat.Messages)
                .WithOne(message => message.Chat)
                .HasForeignKey(message => message.ChatId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ChatMessage>(entity =>
        {
            entity.ToTable("chat_messages");
            entity.HasKey(message => message.Id);
            entity.Property(message => message.Id).UseIdentityByDefaultColumn();
            entity.Property(message => message.Role).HasConversion<string>().HasMaxLength(16).IsRequired();
            entity.Property(message => message.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            entity.Property(message => message.Content).HasColumnType("text").IsRequired();
            entity.Property(message => message.CreatedAtUtc).IsRequired();
            entity.Property(message => message.Sources).HasColumnType("text[]").IsRequired();
            entity.Property(message => message.Error).HasMaxLength(2000);
            entity.HasIndex(message => new { message.ChatId, message.Id });
        });
    }
}
