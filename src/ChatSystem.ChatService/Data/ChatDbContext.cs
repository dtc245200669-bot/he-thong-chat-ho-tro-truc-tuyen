using Microsoft.EntityFrameworkCore;

namespace ChatSystem.ChatService.Data;

public sealed class ChatDbContext(DbContextOptions<ChatDbContext> options) : DbContext(options)
{
    public DbSet<ConversationEntity> Conversations => Set<ConversationEntity>();
    public DbSet<ChatMessageEntity> Messages => Set<ChatMessageEntity>();
    public DbSet<OutboxEventEntity> OutboxEvents => Set<OutboxEventEntity>();
    public DbSet<ConversationHistoryReadEntity> ConversationHistories => Set<ConversationHistoryReadEntity>();
    public DbSet<ConversationHistoryMessageReadEntity> ConversationHistoryMessages => Set<ConversationHistoryMessageReadEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ConversationEntity>(entity =>
        {
            entity.ToTable("conversations", "public");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.CustomerName).HasMaxLength(100).IsRequired();
            entity.Property(x => x.AgentName).HasMaxLength(100);
            entity.Property(x => x.Subject).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(20).IsRequired();
            entity.HasIndex(x => x.Status);
            entity.HasIndex(x => x.CreatedAt);
        });

        modelBuilder.Entity<ChatMessageEntity>(entity =>
        {
            entity.ToTable("chat_messages", "public");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.SenderName).HasMaxLength(100).IsRequired();
            entity.Property(x => x.SenderRole).HasMaxLength(20).IsRequired();
            entity.Property(x => x.Content).HasMaxLength(4000).IsRequired();
            entity.HasIndex(x => new { x.ConversationId, x.SentAt });
            entity.HasOne(x => x.Conversation)
                .WithMany(x => x.Messages)
                .HasForeignKey(x => x.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<OutboxEventEntity>(entity =>
        {
            entity.ToTable("outbox_events", "public");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.EventType).HasMaxLength(100).IsRequired();
            entity.Property(x => x.RoutingKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.PayloadJson).IsRequired();
            entity.Property(x => x.CorrelationId).HasMaxLength(64).IsRequired();
            entity.HasIndex(x => x.PublishedAt);
        });

        modelBuilder.Entity<ConversationHistoryReadEntity>(entity =>
        {
            entity.ToTable("conversation_histories", "history");
            entity.HasKey(x => x.ConversationId);
        });

        modelBuilder.Entity<ConversationHistoryMessageReadEntity>(entity =>
        {
            entity.ToTable("conversation_history_messages", "history");
            entity.HasKey(x => x.MessageId);
            entity.HasIndex(x => new { x.ConversationId, x.SentAt });
        });
    }
}
