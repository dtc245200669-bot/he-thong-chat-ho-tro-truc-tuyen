using System.Text.Json;
using ChatSystem.Contracts;
using ChatSystem.HistoryWorker.Data;
using Microsoft.EntityFrameworkCore;

namespace ChatSystem.HistoryWorker.Services;

public sealed class HistoryEventProcessor(
    HistoryDbContext db,
    ILogger<HistoryEventProcessor> logger)
{
    public async Task<bool> ProcessEventAsync(
        string routingKey,
        string? eventTypeHeader,
        string payloadJson,
        CancellationToken cancellationToken = default)
    {
        var eventType = ResolveEventType(routingKey, eventTypeHeader);
        if (eventType is null)
        {
            logger.LogWarning("Unknown event type. RoutingKey={RoutingKey}, TypeHeader={TypeHeader}", routingKey, eventTypeHeader);
            return false;
        }

        return eventType switch
        {
            nameof(ConversationCreatedEvent) => await HandleCreatedAsync(payloadJson, cancellationToken),
            nameof(AgentJoinedEvent) => await HandleAgentJoinedAsync(payloadJson, cancellationToken),
            nameof(MessageSentEvent) => await HandleMessageSentAsync(payloadJson, cancellationToken),
            nameof(ConversationClosedEvent) => await HandleClosedAsync(payloadJson, cancellationToken),
            _ => false
        };
    }

    private static string? ResolveEventType(string routingKey, string? eventTypeHeader)
    {
        if (!string.IsNullOrWhiteSpace(eventTypeHeader))
        {
            return eventTypeHeader;
        }

        return routingKey switch
        {
            ChatTopology.ConversationCreatedRoutingKey => nameof(ConversationCreatedEvent),
            ChatTopology.AgentJoinedRoutingKey => nameof(AgentJoinedEvent),
            ChatTopology.MessageSentRoutingKey => nameof(MessageSentEvent),
            ChatTopology.ConversationClosedRoutingKey => nameof(ConversationClosedEvent),
            _ => null
        };
    }

    private async Task<bool> HandleCreatedAsync(string payloadJson, CancellationToken cancellationToken)
    {
        var evt = JsonSerializer.Deserialize<ConversationCreatedEvent>(payloadJson);
        if (evt is null) return false;

        if (await IsAlreadyProcessedAsync(evt.EventId, cancellationToken))
        {
            logger.LogInformation("Duplicate event {EventId} ({EventType}) skipped.", evt.EventId, nameof(ConversationCreatedEvent));
            return true;
        }

        var existing = await db.ConversationHistories
            .FirstOrDefaultAsync(x => x.ConversationId == evt.ConversationId, cancellationToken);

        var now = DateTimeOffset.UtcNow;
        if (existing is null)
        {
            db.ConversationHistories.Add(new ConversationHistoryEntity
            {
                ConversationId = evt.ConversationId,
                CustomerName = evt.CustomerName,
                Subject = evt.Subject,
                Status = evt.Status,
                CreatedAt = evt.CreatedAt,
                MessageCount = 0,
                LastUpdatedAt = now
            });
        }
        else
        {
            existing.CustomerName = evt.CustomerName;
            existing.Subject = evt.Subject;
            existing.CreatedAt = evt.CreatedAt;
            existing.LastUpdatedAt = now;
        }

        await MarkProcessedAsync(evt.EventId, nameof(ConversationCreatedEvent), now, cancellationToken);
        logger.LogInformation("Archived ConversationCreated for {ConversationId}. CorrelationId={CorrelationId}",
            evt.ConversationId, evt.CorrelationId);
        return true;
    }

    private async Task<bool> HandleAgentJoinedAsync(string payloadJson, CancellationToken cancellationToken)
    {
        var evt = JsonSerializer.Deserialize<AgentJoinedEvent>(payloadJson);
        if (evt is null) return false;

        if (await IsAlreadyProcessedAsync(evt.EventId, cancellationToken))
        {
            logger.LogInformation("Duplicate event {EventId} ({EventType}) skipped.", evt.EventId, nameof(AgentJoinedEvent));
            return true;
        }

        var now = DateTimeOffset.UtcNow;
        var history = await GetOrCreateStubHistoryAsync(evt.ConversationId, evt.JoinedAt, now, cancellationToken);

        history.AgentName = evt.AgentName;
        history.JoinedAt = evt.JoinedAt;
        if (history.Status != nameof(ConversationStatus.Closed))
        {
            history.Status = evt.Status;
        }
        history.LastUpdatedAt = now;

        await MarkProcessedAsync(evt.EventId, nameof(AgentJoinedEvent), now, cancellationToken);
        logger.LogInformation("Archived AgentJoined ({AgentName}) for {ConversationId}. CorrelationId={CorrelationId}",
            evt.AgentName, evt.ConversationId, evt.CorrelationId);
        return true;
    }

    private async Task<bool> HandleMessageSentAsync(string payloadJson, CancellationToken cancellationToken)
    {
        var evt = JsonSerializer.Deserialize<MessageSentEvent>(payloadJson);
        if (evt is null) return false;

        if (await IsAlreadyProcessedAsync(evt.EventId, cancellationToken))
        {
            logger.LogInformation("Duplicate event {EventId} ({EventType}) skipped.", evt.EventId, nameof(MessageSentEvent));
            return true;
        }

        var now = DateTimeOffset.UtcNow;
        var history = await GetOrCreateStubHistoryAsync(evt.ConversationId, evt.SentAt, now, cancellationToken);

        var messageExists = await db.ConversationHistoryMessages
            .AnyAsync(m => m.MessageId == evt.MessageId, cancellationToken);

        if (!messageExists)
        {
            db.ConversationHistoryMessages.Add(new ConversationHistoryMessageEntity
            {
                MessageId = evt.MessageId,
                ConversationId = evt.ConversationId,
                SenderName = evt.SenderName,
                SenderRole = evt.SenderRole,
                Content = evt.Content,
                SentAt = evt.SentAt,
                RecordedAt = now
            });

            history.MessageCount += 1;
        }

        if (history.LastMessageAt is null || evt.SentAt >= history.LastMessageAt)
        {
            history.LastMessageAt = evt.SentAt;
            history.LastMessagePreview = evt.Content.Length > 500
                ? evt.Content[..500]
                : evt.Content;
        }

        history.LastUpdatedAt = now;

        await MarkProcessedAsync(evt.EventId, nameof(MessageSentEvent), now, cancellationToken);
        logger.LogInformation("Archived MessageSent ({MessageId}) for {ConversationId}. TotalMessages={Count}. CorrelationId={CorrelationId}",
            evt.MessageId, evt.ConversationId, history.MessageCount, evt.CorrelationId);
        return true;
    }

    private async Task<bool> HandleClosedAsync(string payloadJson, CancellationToken cancellationToken)
    {
        var evt = JsonSerializer.Deserialize<ConversationClosedEvent>(payloadJson);
        if (evt is null) return false;

        if (await IsAlreadyProcessedAsync(evt.EventId, cancellationToken))
        {
            logger.LogInformation("Duplicate event {EventId} ({EventType}) skipped.", evt.EventId, nameof(ConversationClosedEvent));
            return true;
        }

        var now = DateTimeOffset.UtcNow;
        var history = await GetOrCreateStubHistoryAsync(evt.ConversationId, evt.ClosedAt, now, cancellationToken);

        history.Status = evt.Status;
        history.ClosedAt = evt.ClosedAt;
        history.LastUpdatedAt = now;

        await MarkProcessedAsync(evt.EventId, nameof(ConversationClosedEvent), now, cancellationToken);
        logger.LogInformation("Archived ConversationClosed for {ConversationId} by {ClosedBy}. CorrelationId={CorrelationId}",
            evt.ConversationId, evt.ClosedBy, evt.CorrelationId);
        return true;
    }

    private async Task<bool> IsAlreadyProcessedAsync(Guid eventId, CancellationToken cancellationToken) =>
        await db.ProcessedEvents.AnyAsync(x => x.EventId == eventId, cancellationToken);

    private async Task<ConversationHistoryEntity> GetOrCreateStubHistoryAsync(
        Guid conversationId,
        DateTimeOffset fallbackCreatedAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var history = await db.ConversationHistories
            .FirstOrDefaultAsync(x => x.ConversationId == conversationId, cancellationToken);

        if (history is not null)
        {
            return history;
        }

        history = new ConversationHistoryEntity
        {
            ConversationId = conversationId,
            CustomerName = "Unknown",
            Subject = "Pending sync",
            Status = nameof(ConversationStatus.Waiting),
            CreatedAt = fallbackCreatedAt,
            LastUpdatedAt = now
        };
        db.ConversationHistories.Add(history);
        return history;
    }

    private async Task MarkProcessedAsync(
        Guid eventId,
        string eventType,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        db.ProcessedEvents.Add(new ProcessedEventEntity
        {
            EventId = eventId,
            EventType = eventType,
            ProcessedAt = now
        });

        await db.SaveChangesAsync(cancellationToken);
    }
}
