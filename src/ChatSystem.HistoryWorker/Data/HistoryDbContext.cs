using Microsoft.EntityFrameworkCore;

namespace ChatSystem.HistoryWorker.Data;

public sealed class HistoryDbContext(DbContextOptions<HistoryDbContext> options) : DbContext(options)
{
    public DbSet<ConversationHistoryEntity> ConversationHistories => Set<ConversationHistoryEntity>();
    public DbSet<ConversationHistoryMessageEntity> ConversationHistoryMessages => Set<ConversationHistoryMessageEntity>();
    public DbSet<ProcessedEventEntity> ProcessedEvents => Set<ProcessedEventEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ConversationHistoryEntity>(entity =>
        {
            entity.ToTable("conversation_histories", "history");
            entity.HasKey(x => x.ConversationId);
            entity.Property(x => x.CustomerName).HasMaxLength(100).IsRequired();
            entity.Property(x => x.AgentName).HasMaxLength(100);
            entity.Property(x => x.Subject).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(20).IsRequired();
            entity.Property(x => x.LastMessagePreview).HasMaxLength(500);
        });

        modelBuilder.Entity<ConversationHistoryMessageEntity>(entity =>
        {
            entity.ToTable("conversation_history_messages", "history");
            entity.HasKey(x => x.MessageId);
            entity.Property(x => x.SenderName).HasMaxLength(100).IsRequired();
            entity.Property(x => x.SenderRole).HasMaxLength(20).IsRequired();
            entity.Property(x => x.Content).HasMaxLength(4000).IsRequired();
            entity.HasIndex(x => new { x.ConversationId, x.SentAt });
        });

        modelBuilder.Entity<ProcessedEventEntity>(entity =>
        {
            entity.ToTable("processed_events", "history");
            entity.HasKey(x => x.EventId);
            entity.Property(x => x.EventType).HasMaxLength(100).IsRequired();
        });
    }
}
