using System.Text.Json;
using ChatSystem.Contracts;
using ChatSystem.HistoryWorker.Data;
using ChatSystem.HistoryWorker.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatSystem.Tests;

public sealed class HistoryEventProcessorTests
{
    private static HistoryDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<HistoryDbContext>()
            .UseInMemoryDatabase($"history_test_{Guid.NewGuid():N}")
            .Options;
        return new HistoryDbContext(options);
    }

    [Fact]
    public async Task ProcessEvents_UpdatesHistoryAndIsIdempotentOnDuplicateDelivery()
    {
        await using var db = CreateDbContext();
        var processor = new HistoryEventProcessor(db, NullLogger<HistoryEventProcessor>.Instance);
        var convId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        var created = new ConversationCreatedEvent(
            Guid.NewGuid(), convId, "Mai", "Hỏi bảo hành", "Waiting", now, now, "c1");
        Assert.True(await processor.ProcessEventAsync(
            ChatTopology.ConversationCreatedRoutingKey,
            nameof(ConversationCreatedEvent),
            JsonSerializer.Serialize(created)));

        var joined = new AgentJoinedEvent(
            Guid.NewGuid(), convId, "Agent Tú", "Active", now.AddSeconds(5), now.AddSeconds(5), "c2");
        Assert.True(await processor.ProcessEventAsync(
            ChatTopology.AgentJoinedRoutingKey,
            nameof(AgentJoinedEvent),
            JsonSerializer.Serialize(joined)));

        var msgEvent = new MessageSentEvent(
            Guid.NewGuid(), Guid.NewGuid(), convId, "Mai", "Customer", "Sản phẩm còn bảo hành không?",
            now.AddSeconds(10), now.AddSeconds(10), "c3");
        var msgJson = JsonSerializer.Serialize(msgEvent);

        Assert.True(await processor.ProcessEventAsync(
            ChatTopology.MessageSentRoutingKey,
            nameof(MessageSentEvent),
            msgJson));

        // Simulate duplicate RabbitMQ delivery of the exact same event
        Assert.True(await processor.ProcessEventAsync(
            ChatTopology.MessageSentRoutingKey,
            nameof(MessageSentEvent),
            msgJson));

        var closed = new ConversationClosedEvent(
            Guid.NewGuid(), convId, "Agent Tú", "Completed", "Closed", now.AddSeconds(30), now.AddSeconds(30), "c4");
        Assert.True(await processor.ProcessEventAsync(
            ChatTopology.ConversationClosedRoutingKey,
            nameof(ConversationClosedEvent),
            JsonSerializer.Serialize(closed)));

        var history = await db.ConversationHistories.SingleAsync(x => x.ConversationId == convId);
        Assert.Equal("Closed", history.Status);
        Assert.Equal("Agent Tú", history.AgentName);
        Assert.Equal(1, history.MessageCount);
        Assert.Equal("Sản phẩm còn bảo hành không?", history.LastMessagePreview);

        var messagesCount = await db.ConversationHistoryMessages.CountAsync(x => x.ConversationId == convId);
        Assert.Equal(1, messagesCount);
    }
}
