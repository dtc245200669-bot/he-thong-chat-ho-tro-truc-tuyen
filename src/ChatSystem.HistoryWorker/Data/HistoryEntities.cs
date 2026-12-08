namespace ChatSystem.HistoryWorker.Data;

public sealed class ConversationHistoryEntity
{
    public Guid ConversationId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string? AgentName { get; set; }
    public string Subject { get; set; } = string.Empty;
    public string Status { get; set; } = "Waiting";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? JoinedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public int MessageCount { get; set; }
    public DateTimeOffset? LastMessageAt { get; set; }
    public string? LastMessagePreview { get; set; }
    public DateTimeOffset LastUpdatedAt { get; set; }
}

public sealed class ConversationHistoryMessageEntity
{
    public Guid MessageId { get; set; }
    public Guid ConversationId { get; set; }
    public string SenderName { get; set; } = string.Empty;
    public string SenderRole { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public DateTimeOffset SentAt { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
}

public sealed class ProcessedEventEntity
{
    public Guid EventId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public DateTimeOffset ProcessedAt { get; set; }
}
