using System.Text;
using System.Text.Json;
using ChatSystem.Contracts;
using ChatSystem.HistoryWorker.Services;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace ChatSystem.HistoryWorker.Workers;

public sealed class RabbitMqHistoryWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<RabbitMqOptions> options,
    ILogger<RabbitMqHistoryWorker> logger) : BackgroundService
{
    private readonly RabbitMqOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("RabbitMqHistoryWorker starting. Target RabbitMQ={Host}:{Port}", _options.Host, _options.Port);

        while (!stoppingToken.IsCancellationRequested)
        {
            IConnection? connection = null;
            IChannel? channel = null;

            try
            {
                var factory = new ConnectionFactory
                {
                    HostName = _options.Host,
                    Port = _options.Port,
                    UserName = _options.Username,
                    Password = _options.Password,
                    VirtualHost = _options.VirtualHost,
                    AutomaticRecoveryEnabled = true
                };

                connection = await factory.CreateConnectionAsync(stoppingToken);
                channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

                await DeclareTopologyAsync(channel, stoppingToken);
                await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 10, global: false, cancellationToken: stoppingToken);

                var connectionLostTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                connection.ConnectionShutdownAsync += (_, args) =>
                {
                    logger.LogWarning("RabbitMQ connection shutdown: {ReplyText}", args.ReplyText);
                    connectionLostTcs.TrySetResult();
                    return Task.CompletedTask;
                };

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, ea) =>
                {
                    await HandleDeliveryAsync(channel, ea, stoppingToken);
                };

                await channel.BasicConsumeAsync(
                    queue: ChatTopology.HistoryQueueName,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: stoppingToken);

                logger.LogInformation("HistoryWorker listening on queue {Queue}.", ChatTopology.HistoryQueueName);

                using var cancelReg = stoppingToken.Register(() => connectionLostTcs.TrySetCanceled());
                await connectionLostTcs.Task;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "RabbitMQ connection failed or dropped. Retrying in 5s...");
            }
            finally
            {
                if (channel is not null)
                {
                    try { await channel.DisposeAsync(); } catch { /* ignore */ }
                }
                if (connection is not null)
                {
                    try { await connection.DisposeAsync(); } catch { /* ignore */ }
                }
            }

            if (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private async Task HandleDeliveryAsync(IChannel channel, BasicDeliverEventArgs ea, CancellationToken stoppingToken)
    {
        var correlationId = ea.BasicProperties.CorrelationId ?? "none";
        var eventType = ea.BasicProperties.Type;
        var payloadJson = Encoding.UTF8.GetString(ea.Body.Span);

        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            ["CorrelationId"] = correlationId,
            ["RoutingKey"] = ea.RoutingKey
        });

        try
        {
            const int maxTransientRetries = 3;
            for (var attempt = 1; attempt <= maxTransientRetries; attempt++)
            {
                try
                {
                    using var serviceScope = scopeFactory.CreateScope();
                    var processor = serviceScope.ServiceProvider.GetRequiredService<HistoryEventProcessor>();

                    var handled = await processor.ProcessEventAsync(ea.RoutingKey, eventType, payloadJson, stoppingToken);
                    if (!handled)
                    {
                        logger.LogError("Unrecognized or invalid message routed to DLQ. DeliveryTag={DeliveryTag}", ea.DeliveryTag);
                        await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
                        return;
                    }

                    await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
                    return;
                }
                catch (JsonException jsonEx)
                {
                    logger.LogError(jsonEx, "Malformed JSON payload routed to DLQ. DeliveryTag={DeliveryTag}", ea.DeliveryTag);
                    await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
                    return;
                }
                catch (Exception ex) when (attempt < maxTransientRetries && !stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Transient error processing delivery {DeliveryTag} (attempt {Attempt}/{Max}). Retrying...",
                        ea.DeliveryTag, attempt, maxTransientRetries);
                    await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), stoppingToken);
                }
            }

            logger.LogError("Exhausted retries for delivery {DeliveryTag}. Moving to DLQ.", ea.DeliveryTag);
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unexpected failure handling delivery {DeliveryTag}.", ea.DeliveryTag);
        }
    }

    private static async Task DeclareTopologyAsync(IChannel channel, CancellationToken cancellationToken)
    {
        await channel.ExchangeDeclareAsync(
            exchange: ChatTopology.DeadLetterExchangeName,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            queue: ChatTopology.HistoryDeadLetterQueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: ChatTopology.HistoryDeadLetterQueueName,
            exchange: ChatTopology.DeadLetterExchangeName,
            routingKey: ChatTopology.HistoryDeadLetterQueueName,
            cancellationToken: cancellationToken);

        await channel.ExchangeDeclareAsync(
            exchange: ChatTopology.ExchangeName,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);

        var queueArgs = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = ChatTopology.DeadLetterExchangeName,
            ["x-dead-letter-routing-key"] = ChatTopology.HistoryDeadLetterQueueName
        };

        await channel.QueueDeclareAsync(
            queue: ChatTopology.HistoryQueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: queueArgs,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: ChatTopology.HistoryQueueName,
            exchange: ChatTopology.ExchangeName,
            routingKey: "#",
            cancellationToken: cancellationToken);
    }
}
