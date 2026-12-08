using ChatSystem.ChatService.Services;
using ChatSystem.Contracts;
using Microsoft.AspNetCore.SignalR;

namespace ChatSystem.ChatService.Hubs;

public sealed class ChatHub(
    ConversationService conversationService,
    ILogger<ChatHub> logger) : Hub
{
    public async Task JoinAgentLobby(string agentName)
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, ConversationService.AgentsLobbyGroup);
        logger.LogInformation("Agent {AgentName} ({ConnectionId}) joined agents lobby.", agentName, Context.ConnectionId);
    }

    public async Task JoinConversation(Guid conversationId, string participantName, string role)
    {
        var correlationId = Guid.NewGuid().ToString("N")[..12];
        using var scope = logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId });

        if (string.Equals(role, nameof(SenderRole.Agent), StringComparison.OrdinalIgnoreCase))
        {
            var joinResult = await conversationService.JoinAsAgentAsync(conversationId, participantName, correlationId);
            if (!joinResult.Success)
            {
                await Clients.Caller.SendAsync("HubError", joinResult.ErrorMessage ?? "Cannot join conversation.");
                return;
            }
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, ConversationService.ConversationGroup(conversationId));

        var current = await conversationService.GetConversationAsync(conversationId);
        if (current is not null)
        {
            await Clients.Caller.SendAsync("ConversationUpdated", current);
        }

        logger.LogInformation(
            "Participant {ParticipantName} ({Role}) joined SignalR group for conversation {ConversationId}.",
            participantName, role, conversationId);
    }

    public async Task LeaveConversation(Guid conversationId, string participantName)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, ConversationService.ConversationGroup(conversationId));
        logger.LogInformation(
            "Participant {ParticipantName} left SignalR group for conversation {ConversationId}.",
            participantName, conversationId);
    }

    public async Task SendMessage(Guid conversationId, string senderName, string senderRole, string content)
    {
        var correlationId = Guid.NewGuid().ToString("N")[..12];
        using var scope = logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId });

        var result = await conversationService.SendMessageAsync(
            conversationId,
            senderName,
            senderRole,
            content,
            correlationId);

        if (!result.Success)
        {
            await Clients.Caller.SendAsync("HubError", result.ErrorMessage ?? "Failed to send message.");
        }
    }

    public async Task CloseConversation(Guid conversationId, string closedBy, string? reason = null)
    {
        var correlationId = Guid.NewGuid().ToString("N")[..12];
        using var scope = logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId });

        var result = await conversationService.CloseConversationAsync(
            conversationId,
            new CloseConversationRequest(closedBy, reason),
            correlationId);

        if (!result.Success)
        {
            await Clients.Caller.SendAsync("HubError", result.ErrorMessage ?? "Failed to close conversation.");
        }
    }
}
