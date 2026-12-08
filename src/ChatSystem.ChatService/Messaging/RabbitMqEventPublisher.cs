using System.Text;
using ChatSystem.Contracts;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace ChatSystem.ChatService.Messaging;

public interface IRabbitMqEventPublisher
{
    bool IsConnected { get; }
    Task<bool> TryPublishAsync(
        Guid eventId,
        string eventType,
        string routingKey,
        string payloadJson,
        string correlationId,
        CancellationToken cancellationToken = default);
}

public sealed class RabbitMqEventPublisher(
    IOptions<RabbitMqOptions> options,
    ILogger<RabbitMqEventPublisher> logger) : IRabbitMqEventPublisher, IAsyncDisposable
{
    private readonly RabbitMqOptions _options = options.Value;
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private IConnection? _connection;
    private IChannel? _channel;
    private bool _topologyDeclared;

    public bool IsConnected => _connection is { IsOpen: true } && _channel is { IsOpen: true };

    public async Task<bool> TryPublishAsync(
        Guid eventId,
        string eventType,
        string routingKey,
        string payloadJson,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        await _syncLock.WaitAsync(cancellationToken);
        try
        {
            var channel = await EnsureChannelAsync(cancellationToken);
            var body = Encoding.UTF8.GetBytes(payloadJson);
            var properties = new BasicProperties
            {
                Persistent = true,
                ContentType = "application/json",
                MessageId = eventId.ToString(),
                Type = eventType,
                CorrelationId = correlationId,
                Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            };

            await channel.BasicPublishAsync(
                exchange: ChatTopology.ExchangeName,
                routingKey: routingKey,
                mandatory: false,
                basicProperties: properties,
                body: body,
                cancellationToken: cancellationToken);

            logger.LogInformation(
                "Published event {EventType} ({EventId}) to RabbitMQ exchange {Exchange} with routing key {RoutingKey}. CorrelationId={CorrelationId}",
                eventType, eventId, ChatTopology.ExchangeName, routingKey, correlationId);

            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "Failed to publish event {EventType} ({EventId}) to RabbitMQ. Event remains queued in outbox for retry. CorrelationId={CorrelationId}",
                eventType, eventId, correlationId);

            await ResetConnectionAsync();
            return false;
        }
        finally
        {
            _syncLock.Release();
        }
    }

    private async Task<IChannel> EnsureChannelAsync(CancellationToken cancellationToken)
    {
        if (_connection is not { IsOpen: true })
        {
            await ResetConnectionAsync();

            var factory = new ConnectionFactory
            {
                HostName = _options.Host,
                Port = _options.Port,
                UserName = _options.Username,
                Password = _options.Password,
                VirtualHost = _options.VirtualHost,
                AutomaticRecoveryEnabled = true,
                RequestedConnectionTimeout = TimeSpan.FromSeconds(5)
            };

            _connection = await factory.CreateConnectionAsync(cancellationToken);
            _topologyDeclared = false;
            logger.LogInformation("Connected to RabbitMQ at {Host}:{Port}.", _options.Host, _options.Port);
        }

        if (_channel is not { IsOpen: true })
        {
            if (_channel is not null)
            {
                await _channel.DisposeAsync();
            }

            _channel = await _connection.CreateChannelAsync(cancellationToken: cancellationToken);
            _topologyDeclared = false;
        }

        if (!_topologyDeclared)
        {
            await _channel.ExchangeDeclareAsync(
                exchange: ChatTopology.DeadLetterExchangeName,
                type: ExchangeType.Direct,
                durable: true,
                autoDelete: false,
                cancellationToken: cancellationToken);

            await _channel.QueueDeclareAsync(
                queue: ChatTopology.HistoryDeadLetterQueueName,
                durable: true,
                exclusive: false,
                autoDelete: false,
                cancellationToken: cancellationToken);

            await _channel.QueueBindAsync(
                queue: ChatTopology.HistoryDeadLetterQueueName,
                exchange: ChatTopology.DeadLetterExchangeName,
                routingKey: ChatTopology.HistoryDeadLetterQueueName,
                cancellationToken: cancellationToken);

            await _channel.ExchangeDeclareAsync(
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

            await _channel.QueueDeclareAsync(
                queue: ChatTopology.HistoryQueueName,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: queueArgs,
                cancellationToken: cancellationToken);

            await _channel.QueueBindAsync(
                queue: ChatTopology.HistoryQueueName,
                exchange: ChatTopology.ExchangeName,
                routingKey: "#",
                cancellationToken: cancellationToken);

            _topologyDeclared = true;
        }

        return _channel;
    }

    private async Task ResetConnectionAsync()
    {
        _topologyDeclared = false;

        if (_channel is not null)
        {
            try { await _channel.DisposeAsync(); } catch { /* ignore cleanup error */ }
            _channel = null;
        }

        if (_connection is not null)
        {
            try { await _connection.DisposeAsync(); } catch { /* ignore cleanup error */ }
            _connection = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await ResetConnectionAsync();
        _syncLock.Dispose();
    }
}
