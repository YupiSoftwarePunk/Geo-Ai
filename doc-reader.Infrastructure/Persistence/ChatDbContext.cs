using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

public sealed class ChatDbContext(DbContextOptions<ChatDbContext> options) : DbContext(options)
{
    public DbSet<Chat> Chats => Set<Chat>();
    public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<AuthSession> AuthSessions => Set<AuthSession>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AppUser>(entity =>
        {
            entity.ToTable("users");
            entity.HasKey(user => user.Id);
            entity.Property(user => user.Username).HasMaxLength(100).IsRequired();
            entity.Property(user => user.NormalizedUsername).HasMaxLength(100).IsRequired();
            entity.HasIndex(user => user.NormalizedUsername).IsUnique();
            entity.Property(user => user.PasswordHash).IsRequired();
            entity.Property(user => user.Role).HasMaxLength(16).IsRequired();
            entity.ToTable(table => table.HasCheckConstraint("CK_users_role", "\"Role\" IN ('user', 'admin')"));
        });
        modelBuilder.Entity<AuthSession>(entity =>
        {
            entity.ToTable("auth_sessions");
            entity.HasKey(session => session.Id);
            entity.HasOne<AppUser>().WithMany().HasForeignKey(session => session.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(session => session.ExpiresAtUtc);
        });
        modelBuilder.Entity<Chat>(entity =>
        {
            entity.ToTable("chats");
            entity.HasKey(chat => chat.Id);
            entity.HasOne<AppUser>().WithMany().HasForeignKey(chat => chat.UserId)
                .OnDelete(DeleteBehavior.Restrict);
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
