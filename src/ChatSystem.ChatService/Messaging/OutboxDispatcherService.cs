using ChatSystem.ChatService.Data;
using Microsoft.EntityFrameworkCore;

namespace ChatSystem.ChatService.Messaging;

public sealed class OutboxDispatcherService(
    IServiceScopeFactory scopeFactory,
    IRabbitMqEventPublisher publisher,
    ILogger<OutboxDispatcherService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("OutboxDispatcherService started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await DispatchPendingAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Error in OutboxDispatcherService loop.");
            }

            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        }
    }

    private async Task DispatchPendingAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ChatDbContext>();

        var pending = await db.OutboxEvents
            .Where(x => x.PublishedAt == null)
            .OrderBy(x => x.CreatedAt)
            .Take(50)
            .ToListAsync(cancellationToken);

        if (pending.Count == 0)
        {
            return;
        }

        foreach (var item in pending)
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
                item.LastError = null;
            }
            else
            {
                item.RetryCount += 1;
                item.LastError = $"RabbitMQ publish failed at {DateTimeOffset.UtcNow:O}";
                await db.SaveChangesAsync(cancellationToken);
                break; // Broker is down; wait for next cycle
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
