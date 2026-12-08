using System.Text.Json;
using ChatSystem.ChatService.Data;
using ChatSystem.ChatService.Hubs;
using ChatSystem.ChatService.Messaging;
using ChatSystem.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace ChatSystem.ChatService.Services;

public sealed record ServiceResult<T>(bool Success, T? Data, string? ErrorMessage, int StatusCode = 200)
{
    public static ServiceResult<T> Ok(T data, int statusCode = 200) => new(true, data, null, statusCode);
    public static ServiceResult<T> Fail(string error, int statusCode) => new(false, default, error, statusCode);
}

public sealed class ConversationService(
    ChatDbContext db,
    IRabbitMqEventPublisher publisher,
    IHubContext<ChatHub> hubContext,
    ILogger<ConversationService> logger)
{
    public static string ConversationGroup(Guid conversationId) => $"conversation-{conversationId}";
    public const string AgentsLobbyGroup = "agents-lobby";

    public async Task<ServiceResult<ConversationDto>> CreateConversationAsync(
        CreateConversationRequest request,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        var customerName = request.CustomerName?.Trim();
        var subject = request.Subject?.Trim();

        if (string.IsNullOrWhiteSpace(customerName))
        {
            return ServiceResult<ConversationDto>.Fail("CustomerName is required.", 400);
        }

        if (string.IsNullOrWhiteSpace(subject))
        {
            return ServiceResult<ConversationDto>.Fail("Subject is required.", 400);
        }

        var now = DateTimeOffset.UtcNow;
        var conversation = new ConversationEntity
        {
            Id = Guid.NewGuid(),
            CustomerName = customerName,
            Subject = subject,
            Status = nameof(ConversationStatus.Waiting),
            CreatedAt = now
        };

        db.Conversations.Add(conversation);

        var createdEvent = new ConversationCreatedEvent(
            EventId: Guid.NewGuid(),
            ConversationId: conversation.Id,
            CustomerName: conversation.CustomerName,
            Subject: conversation.Subject,
            Status: conversation.Status,
            CreatedAt: conversation.CreatedAt,
            OccurredAt: now,
            CorrelationId: correlationId);

        var outboxItems = new List<OutboxEventEntity>
        {
            CreateOutboxItem(createdEvent.EventId, nameof(ConversationCreatedEvent), ChatTopology.ConversationCreatedRoutingKey, createdEvent, correlationId, now)
        };

        var messageCount = 0;
        ChatMessageEntity? initialMsg = null;

        if (!string.IsNullOrWhiteSpace(request.InitialMessage))
        {
            initialMsg = new ChatMessageEntity
            {
                Id = Guid.NewGuid(),
                ConversationId = conversation.Id,
                SenderName = customerName,
                SenderRole = nameof(SenderRole.Customer),
                Content = request.InitialMessage.Trim(),
                SentAt = now
            };
            db.Messages.Add(initialMsg);
            messageCount = 1;

            var msgEvent = new MessageSentEvent(
                EventId: Guid.NewGuid(),
                MessageId: initialMsg.Id,
                ConversationId: conversation.Id,
                SenderName: initialMsg.SenderName,
                SenderRole: initialMsg.SenderRole,
                Content: initialMsg.Content,
                SentAt: initialMsg.SentAt,
                OccurredAt: now,
                CorrelationId: correlationId);

            outboxItems.Add(CreateOutboxItem(msgEvent.EventId, nameof(MessageSentEvent), ChatTopology.MessageSentRoutingKey, msgEvent, correlationId, now));
        }

        db.OutboxEvents.AddRange(outboxItems);
        await db.SaveChangesAsync(cancellationToken);

        await TryPublishOutboxItemsAsync(outboxItems, cancellationToken);

        var dto = ToDto(conversation, messageCount, history: null);
        await hubContext.Clients.Group(AgentsLobbyGroup).SendAsync("ConversationCreated", dto, cancellationToken);

        logger.LogInformation(
            "Created conversation {ConversationId} for customer {CustomerName} with status {Status}.",
            conversation.Id, conversation.CustomerName, conversation.Status);

        return ServiceResult<ConversationDto>.Ok(dto, 201);
    }

    public async Task<IReadOnlyList<ConversationDto>> ListConversationsAsync(
        string? status,
        CancellationToken cancellationToken = default)
    {
        var query = db.Conversations.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<ConversationStatus>(status.Trim(), ignoreCase: true, out var parsed))
            {
                return [];
            }

            var normalized = parsed.ToString();
            query = query.Where(c => c.Status == normalized);
        }

        var conversations = await query
            .OrderByDescending(c => c.CreatedAt)
            .ToListAsync(cancellationToken);

        if (conversations.Count == 0)
        {
            return [];
        }

        var ids = conversations.Select(c => c.Id).ToList();

        var counts = await db.Messages.AsNoTracking()
            .Where(m => ids.Contains(m.ConversationId))
            .GroupBy(m => m.ConversationId)
            .Select(g => new { ConversationId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ConversationId, x => x.Count, cancellationToken);

        var histories = await db.ConversationHistories.AsNoTracking()
            .Where(h => ids.Contains(h.ConversationId))
            .ToDictionaryAsync(h => h.ConversationId, cancellationToken);

        return conversations
            .Select(c => ToDto(c, counts.GetValueOrDefault(c.Id, 0), histories.GetValueOrDefault(c.Id)))
            .ToList();
    }

    public async Task<ConversationDto?> GetConversationAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        var conversation = await db.Conversations.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken);

        if (conversation is null)
        {
            return null;
        }

        var count = await db.Messages.AsNoTracking()
            .CountAsync(m => m.ConversationId == conversationId, cancellationToken);

        var history = await db.ConversationHistories.AsNoTracking()
            .FirstOrDefaultAsync(h => h.ConversationId == conversationId, cancellationToken);

        return ToDto(conversation, count, history);
    }

    public async Task<ServiceResult<ConversationMessagesResponse>> GetMessagesAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        var conversation = await db.Conversations.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken);

        if (conversation is null)
        {
            return ServiceResult<ConversationMessagesResponse>.Fail("Conversation not found.", 404);
        }

        if (string.Equals(conversation.Status, nameof(ConversationStatus.Closed), StringComparison.OrdinalIgnoreCase))
        {
            var archivedMessages = await db.ConversationHistoryMessages.AsNoTracking()
                .Where(m => m.ConversationId == conversationId)
                .OrderBy(m => m.SentAt)
                .Select(m => new MessageDto(m.MessageId, m.ConversationId, m.SenderName, m.SenderRole, m.Content, m.SentAt))
                .ToListAsync(cancellationToken);

            if (archivedMessages.Count > 0)
            {
                return ServiceResult<ConversationMessagesResponse>.Ok(
                    new ConversationMessagesResponse(conversationId, conversation.Status, "HistoryWorkerArchive", archivedMessages.Count, archivedMessages));
            }
        }

        var liveMessages = await db.Messages.AsNoTracking()
            .Where(m => m.ConversationId == conversationId)
            .OrderBy(m => m.SentAt)
            .Select(m => new MessageDto(m.Id, m.ConversationId, m.SenderName, m.SenderRole, m.Content, m.SentAt))
            .ToListAsync(cancellationToken);

        return ServiceResult<ConversationMessagesResponse>.Ok(
            new ConversationMessagesResponse(conversationId, conversation.Status, "LiveChatStore", liveMessages.Count, liveMessages));
    }

    public async Task<ServiceResult<ConversationDto>> JoinAsAgentAsync(
        Guid conversationId,
        string agentName,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        var trimmedAgent = agentName?.Trim();
        if (string.IsNullOrWhiteSpace(trimmedAgent))
        {
            return ServiceResult<ConversationDto>.Fail("AgentName is required.", 400);
        }

        var conversation = await db.Conversations
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken);

        if (conversation is null)
        {
            return ServiceResult<ConversationDto>.Fail("Conversation not found.", 404);
        }

        if (conversation.Status == nameof(ConversationStatus.Closed))
        {
            return ServiceResult<ConversationDto>.Fail("Cannot join a closed conversation.", 409);
        }

        var alreadyActiveSameAgent = conversation.Status == nameof(ConversationStatus.Active) &&
                                     string.Equals(conversation.AgentName, trimmedAgent, StringComparison.OrdinalIgnoreCase);

        if (alreadyActiveSameAgent)
        {
            var existingDto = await GetConversationAsync(conversationId, cancellationToken);
            return ServiceResult<ConversationDto>.Ok(existingDto!);
        }

        if (conversation.Status == nameof(ConversationStatus.Active) &&
            !string.Equals(conversation.AgentName, trimmedAgent, StringComparison.OrdinalIgnoreCase))
        {
            return ServiceResult<ConversationDto>.Fail(
                $"Conversation is already handled by agent '{conversation.AgentName}'.", 409);
        }

        var now = DateTimeOffset.UtcNow;
        conversation.AgentName = trimmedAgent;
        conversation.Status = nameof(ConversationStatus.Active);
        conversation.JoinedAt = now;

        var systemMessage = new ChatMessageEntity
        {
            Id = Guid.NewGuid(),
            ConversationId = conversation.Id,
            SenderName = "System",
            SenderRole = nameof(SenderRole.System),
            Content = $"Nhân viên {trimmedAgent} đã tham gia phiên hỗ trợ.",
            SentAt = now
        };
        db.Messages.Add(systemMessage);

        var joinedEvent = new AgentJoinedEvent(
            EventId: Guid.NewGuid(),
            ConversationId: conversation.Id,
            AgentName: trimmedAgent,
            Status: conversation.Status,
            JoinedAt: now,
            OccurredAt: now,
            CorrelationId: correlationId);

        var msgEvent = new MessageSentEvent(
            EventId: Guid.NewGuid(),
            MessageId: systemMessage.Id,
            ConversationId: conversation.Id,
            SenderName: systemMessage.SenderName,
            SenderRole: systemMessage.SenderRole,
            Content: systemMessage.Content,
            SentAt: systemMessage.SentAt,
            OccurredAt: now,
            CorrelationId: correlationId);

        var outboxItems = new List<OutboxEventEntity>
        {
            CreateOutboxItem(joinedEvent.EventId, nameof(AgentJoinedEvent), ChatTopology.AgentJoinedRoutingKey, joinedEvent, correlationId, now),
            CreateOutboxItem(msgEvent.EventId, nameof(MessageSentEvent), ChatTopology.MessageSentRoutingKey, msgEvent, correlationId, now)
        };

        db.OutboxEvents.AddRange(outboxItems);
        await db.SaveChangesAsync(cancellationToken);

        await TryPublishOutboxItemsAsync(outboxItems, cancellationToken);

        var messageCount = await db.Messages.AsNoTracking().CountAsync(m => m.ConversationId == conversationId, cancellationToken);
        var dto = ToDto(conversation, messageCount, history: null);
        var msgDto = new MessageDto(systemMessage.Id, systemMessage.ConversationId, systemMessage.SenderName, systemMessage.SenderRole, systemMessage.Content, systemMessage.SentAt);

        await hubContext.Clients.Group(ConversationGroup(conversationId)).SendAsync("ConversationUpdated", dto, cancellationToken);
        await hubContext.Clients.Group(ConversationGroup(conversationId)).SendAsync("ReceiveMessage", msgDto, cancellationToken);
        await hubContext.Clients.Group(AgentsLobbyGroup).SendAsync("ConversationUpdated", dto, cancellationToken);

        logger.LogInformation("Agent {AgentName} joined conversation {ConversationId}. Status={Status}",
            trimmedAgent, conversationId, conversation.Status);

        return ServiceResult<ConversationDto>.Ok(dto);
    }

    public async Task<ServiceResult<MessageDto>> SendMessageAsync(
        Guid conversationId,
        string senderName,
        string senderRole,
        string content,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        var trimmedName = senderName?.Trim();
        var trimmedContent = content?.Trim();

        if (string.IsNullOrWhiteSpace(trimmedName) || string.IsNullOrWhiteSpace(trimmedContent))
        {
            return ServiceResult<MessageDto>.Fail("SenderName and Content are required.", 400);
        }

        if (!Enum.TryParse<SenderRole>(senderRole, ignoreCase: true, out var parsedRole))
        {
            return ServiceResult<MessageDto>.Fail("Invalid SenderRole. Expected Customer, Agent, or System.", 400);
        }

        var conversation = await db.Conversations
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken);

        if (conversation is null)
        {
            return ServiceResult<MessageDto>.Fail("Conversation not found.", 404);
        }

        if (conversation.Status == nameof(ConversationStatus.Closed))
        {
            return ServiceResult<MessageDto>.Fail("Cannot send messages to a closed conversation.", 409);
        }

        var now = DateTimeOffset.UtcNow;
        var message = new ChatMessageEntity
        {
            Id = Guid.NewGuid(),
            ConversationId = conversationId,
            SenderName = trimmedName,
            SenderRole = parsedRole.ToString(),
            Content = trimmedContent,
            SentAt = now
        };

        db.Messages.Add(message);

        var msgEvent = new MessageSentEvent(
            EventId: Guid.NewGuid(),
            MessageId: message.Id,
            ConversationId: conversationId,
            SenderName: message.SenderName,
            SenderRole: message.SenderRole,
            Content: message.Content,
            SentAt: message.SentAt,
            OccurredAt: now,
            CorrelationId: correlationId);

        var outboxItem = CreateOutboxItem(
            msgEvent.EventId,
            nameof(MessageSentEvent),
            ChatTopology.MessageSentRoutingKey,
            msgEvent,
            correlationId,
            now);

        db.OutboxEvents.Add(outboxItem);
        await db.SaveChangesAsync(cancellationToken);

        await TryPublishOutboxItemsAsync([outboxItem], cancellationToken);

        var msgDto = new MessageDto(message.Id, message.ConversationId, message.SenderName, message.SenderRole, message.Content, message.SentAt);

        await hubContext.Clients.Group(ConversationGroup(conversationId)).SendAsync("ReceiveMessage", msgDto, cancellationToken);

        var totalCount = await db.Messages.AsNoTracking().CountAsync(m => m.ConversationId == conversationId, cancellationToken);
        var updatedDto = ToDto(conversation, totalCount, history: null);
        await hubContext.Clients.Group(AgentsLobbyGroup).SendAsync("ConversationUpdated", updatedDto, cancellationToken);

        logger.LogInformation("Message {MessageId} sent in conversation {ConversationId} by {SenderName} ({SenderRole}).",
            message.Id, conversationId, message.SenderName, message.SenderRole);

        return ServiceResult<MessageDto>.Ok(msgDto, 201);
    }

    public async Task<ServiceResult<ConversationDto>> CloseConversationAsync(
        Guid conversationId,
        CloseConversationRequest? request,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        var conversation = await db.Conversations
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken);

        if (conversation is null)
        {
            return ServiceResult<ConversationDto>.Fail("Conversation not found.", 404);
        }

        if (conversation.Status == nameof(ConversationStatus.Closed))
        {
            var existingDto = await GetConversationAsync(conversationId, cancellationToken);
            return ServiceResult<ConversationDto>.Ok(existingDto!);
        }

        var now = DateTimeOffset.UtcNow;
        var closedBy = string.IsNullOrWhiteSpace(request?.ClosedBy) ? "System" : request.ClosedBy.Trim();
        var reason = string.IsNullOrWhiteSpace(request?.Reason) ? "Phiên hỗ trợ đã kết thúc." : request.Reason.Trim();

        conversation.Status = nameof(ConversationStatus.Closed);
        conversation.ClosedAt = now;

        var systemMessage = new ChatMessageEntity
        {
            Id = Guid.NewGuid(),
            ConversationId = conversationId,
            SenderName = "System",
            SenderRole = nameof(SenderRole.System),
            Content = $"Phiên hỗ trợ đã được đóng bởi {closedBy}.",
            SentAt = now
        };
        db.Messages.Add(systemMessage);

        var msgEvent = new MessageSentEvent(
            EventId: Guid.NewGuid(),
            MessageId: systemMessage.Id,
            ConversationId: conversationId,
            SenderName: systemMessage.SenderName,
            SenderRole: systemMessage.SenderRole,
            Content: systemMessage.Content,
            SentAt: systemMessage.SentAt,
            OccurredAt: now,
            CorrelationId: correlationId);

        var closedEvent = new ConversationClosedEvent(
            EventId: Guid.NewGuid(),
            ConversationId: conversationId,
            ClosedBy: closedBy,
            Reason: reason,
            Status: conversation.Status,
            ClosedAt: now,
            OccurredAt: now,
            CorrelationId: correlationId);

        var outboxItems = new List<OutboxEventEntity>
        {
            CreateOutboxItem(msgEvent.EventId, nameof(MessageSentEvent), ChatTopology.MessageSentRoutingKey, msgEvent, correlationId, now),
            CreateOutboxItem(closedEvent.EventId, nameof(ConversationClosedEvent), ChatTopology.ConversationClosedRoutingKey, closedEvent, correlationId, now)
        };

        db.OutboxEvents.AddRange(outboxItems);
        await db.SaveChangesAsync(cancellationToken);

        await TryPublishOutboxItemsAsync(outboxItems, cancellationToken);

        var count = await db.Messages.AsNoTracking().CountAsync(m => m.ConversationId == conversationId, cancellationToken);
        var dto = ToDto(conversation, count, history: null);
        var msgDto = new MessageDto(systemMessage.Id, systemMessage.ConversationId, systemMessage.SenderName, systemMessage.SenderRole, systemMessage.Content, systemMessage.SentAt);

        await hubContext.Clients.Group(ConversationGroup(conversationId)).SendAsync("ReceiveMessage", msgDto, cancellationToken);
        await hubContext.Clients.Group(ConversationGroup(conversationId)).SendAsync("ConversationClosed", dto, cancellationToken);
        await hubContext.Clients.Group(AgentsLobbyGroup).SendAsync("ConversationClosed", dto, cancellationToken);

        logger.LogInformation("Closed conversation {ConversationId} by {ClosedBy}.", conversationId, closedBy);

        return ServiceResult<ConversationDto>.Ok(dto);
    }

    private async Task TryPublishOutboxItemsAsync(
        IReadOnlyList<OutboxEventEntity> items,
        CancellationToken cancellationToken)
    {
        var anyPublished = false;
        foreach (var item in items)
        {
            var ok = await publisher.TryPublishAsync(
                item.Id,
                item.EventType,
                item.RoutingKey,
                item.PayloadJson,
                item.CorrelationId,
                cancellationToken);

            if (ok)
            {
                item.PublishedAt = DateTimeOffset.UtcNow;
                anyPublished = true;
            }
            else
            {
                item.RetryCount += 1;
                item.LastError = "Initial publish failed; queued in outbox.";
                anyPublished = true;
            }
        }

        if (anyPublished)
        {
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private static OutboxEventEntity CreateOutboxItem<TEvent>(
        Guid eventId,
        string eventType,
        string routingKey,
        TEvent payload,
        string correlationId,
        DateTimeOffset createdAt) => new()
        {
            Id = eventId,
            EventType = eventType,
            RoutingKey = routingKey,
            PayloadJson = JsonSerializer.Serialize(payload),
            CorrelationId = correlationId,
            CreatedAt = createdAt
        };

    private static ConversationDto ToDto(
        ConversationEntity conversation,
        int liveMessageCount,
        ConversationHistoryReadEntity? history) =>
        new(
            Id: conversation.Id,
            CustomerName: conversation.CustomerName,
            AgentName: conversation.AgentName,
            Subject: conversation.Subject,
            Status: conversation.Status,
            CreatedAt: conversation.CreatedAt,
            JoinedAt: conversation.JoinedAt,
            ClosedAt: conversation.ClosedAt,
            MessageCount: Math.Max(liveMessageCount, history?.MessageCount ?? 0),
            HistorySynced: history is not null,
            HistoryLastUpdatedAt: history?.LastUpdatedAt);
}
