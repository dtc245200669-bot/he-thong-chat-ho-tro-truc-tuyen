namespace ChatSystem.Contracts;

public static class ChatTopology
{
    public const string ExchangeName = "chat.events";
    public const string DeadLetterExchangeName = "chat.events.dlx";
    public const string HistoryQueueName = "chat.history.queue";
    public const string HistoryDeadLetterQueueName = "chat.history.dlq";

    public const string ConversationCreatedRoutingKey = "conversation.created";
    public const string AgentJoinedRoutingKey = "conversation.joined";
    public const string MessageSentRoutingKey = "message.sent";
    public const string ConversationClosedRoutingKey = "conversation.closed";
}

public interface IChatEvent
{
    Guid EventId { get; }
    DateTimeOffset OccurredAt { get; }
    string CorrelationId { get; }
}

public sealed record ConversationCreatedEvent(
    Guid EventId,
    Guid ConversationId,
    string CustomerName,
    string Subject,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset OccurredAt,
    string CorrelationId) : IChatEvent;

public sealed record AgentJoinedEvent(
    Guid EventId,
    Guid ConversationId,
    string AgentName,
    string Status,
    DateTimeOffset JoinedAt,
    DateTimeOffset OccurredAt,
    string CorrelationId) : IChatEvent;

public sealed record MessageSentEvent(
    Guid EventId,
    Guid MessageId,
    Guid ConversationId,
    string SenderName,
    string SenderRole,
    string Content,
    DateTimeOffset SentAt,
    DateTimeOffset OccurredAt,
    string CorrelationId) : IChatEvent;

public sealed record ConversationClosedEvent(
    Guid EventId,
    Guid ConversationId,
    string? ClosedBy,
    string? Reason,
    string Status,
    DateTimeOffset ClosedAt,
    DateTimeOffset OccurredAt,
    string CorrelationId) : IChatEvent;
