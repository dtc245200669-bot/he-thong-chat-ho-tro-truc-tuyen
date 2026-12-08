using ChatSystem.ChatService.Data;
using ChatSystem.ChatService.Hubs;
using ChatSystem.ChatService.Messaging;
using ChatSystem.ChatService.Services;
using ChatSystem.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatSystem.Tests;

public sealed class ConversationServiceTests
{
    private static ChatDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<ChatDbContext>()
            .UseInMemoryDatabase($"chat_test_{Guid.NewGuid():N}")
            .Options;
        return new ChatDbContext(options);
    }

    [Fact]
    public async Task Lifecycle_WaitingToActiveToClosed_WorksAndPreventsClosedMessages()
    {
        await using var db = CreateDbContext();
        var publisher = new StubPublisher(shouldSucceed: true);
        var hubContext = new StubHubContext();
        var service = new ConversationService(db, publisher, hubContext, NullLogger<ConversationService>.Instance);

        var created = await service.CreateConversationAsync(
            new CreateConversationRequest("Lan", "Hỗ trợ đơn hàng", "Xin chào"),
            "corr-1");

        Assert.True(created.Success);
        Assert.Equal("Waiting", created.Data!.Status);
        Assert.Equal(1, created.Data.MessageCount);
        Assert.Equal(2, publisher.PublishedEvents.Count);

        var joined = await service.JoinAsAgentAsync(created.Data.Id, "Agent Minh", "corr-2");
        Assert.True(joined.Success);
        Assert.Equal("Active", joined.Data!.Status);
        Assert.Equal("Agent Minh", joined.Data.AgentName);

        var hijackAttempt = await service.JoinAsAgentAsync(created.Data.Id, "Agent Khác", "corr-3");
        Assert.False(hijackAttempt.Success);
        Assert.Equal(409, hijackAttempt.StatusCode);

        var msg = await service.SendMessageAsync(created.Data.Id, "Agent Minh", "Agent", "Mình hỗ trợ bạn ngay", "corr-4");
        Assert.True(msg.Success);

        var closed = await service.CloseConversationAsync(created.Data.Id, new CloseConversationRequest("Agent Minh", "Done"), "corr-5");
        Assert.True(closed.Success);
        Assert.Equal("Closed", closed.Data!.Status);

        var postCloseMsg = await service.SendMessageAsync(created.Data.Id, "Lan", "Customer", "Alo?", "corr-6");
        Assert.False(postCloseMsg.Success);
        Assert.Equal(409, postCloseMsg.StatusCode);
    }

    [Fact]
    public async Task CreateAndSendMessage_WhenRabbitMqDown_SucceedsAndKeepsOutboxUnpublished()
    {
        await using var db = CreateDbContext();
        var publisher = new StubPublisher(shouldSucceed: false);
        var hubContext = new StubHubContext();
        var service = new ConversationService(db, publisher, hubContext, NullLogger<ConversationService>.Instance);

        var created = await service.CreateConversationAsync(
            new CreateConversationRequest("Hùng", "Lỗi đăng nhập", "Không vào được"),
            "corr-down");

        Assert.True(created.Success);
        Assert.Empty(publisher.PublishedEvents);

        var pendingCount = await db.OutboxEvents.CountAsync(x => x.PublishedAt == null);
        Assert.Equal(2, pendingCount);
    }

    private sealed class StubPublisher(bool shouldSucceed) : IRabbitMqEventPublisher
    {
        public bool IsConnected => shouldSucceed;
        public List<(Guid EventId, string RoutingKey)> PublishedEvents { get; } = [];

        public Task<bool> TryPublishAsync(
            Guid eventId,
            string eventType,
            string routingKey,
            string payloadJson,
            string correlationId,
            CancellationToken cancellationToken = default)
        {
            if (shouldSucceed)
            {
                PublishedEvents.Add((eventId, routingKey));
            }
            return Task.FromResult(shouldSucceed);
        }
    }

    private sealed class StubHubContext : IHubContext<ChatHub>
    {
        public IHubClients Clients { get; } = new StubHubClients();
        public IGroupManager Groups => throw new NotImplementedException();
    }

    private sealed class StubHubClients : IHubClients
    {
        private static readonly IClientProxy Proxy = new StubClientProxy();
        public IClientProxy All => Proxy;
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => Proxy;
        public IClientProxy Client(string connectionId) => Proxy;
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => Proxy;
        public IClientProxy Group(string groupName) => Proxy;
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => Proxy;
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => Proxy;
        public IClientProxy User(string userId) => Proxy;
        public IClientProxy Users(IReadOnlyList<string> userIds) => Proxy;
    }

    private sealed class StubClientProxy : IClientProxy
    {
        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
