namespace ChatSystem.Contracts;

public sealed record CreateConversationRequest(
    string CustomerName,
    string Subject,
    string? InitialMessage = null);

public sealed record JoinConversationRequest(string AgentName);

public sealed record CloseConversationRequest(
    string? ClosedBy = null,
    string? Reason = null);

public sealed record ConversationDto(
    Guid Id,
    string CustomerName,
    string? AgentName,
    string Subject,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? JoinedAt,
    DateTimeOffset? ClosedAt,
    int MessageCount,
    bool HistorySynced,
    DateTimeOffset? HistoryLastUpdatedAt);

public sealed record MessageDto(
    Guid Id,
    Guid ConversationId,
    string SenderName,
    string SenderRole,
    string Content,
    DateTimeOffset SentAt);

public sealed record ConversationMessagesResponse(
    Guid ConversationId,
    string Status,
    string Source,
    int TotalMessages,
    IReadOnlyList<MessageDto> Messages);
