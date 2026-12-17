using System.Text.Json;
using AsyncVideoProcessing.Shared.Messaging;
using MediaApi.Configuration;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace MediaApi.Messaging;

public sealed class RabbitMqPublisher(
    IOptions<RabbitMqOptions> options,
    ILogger<RabbitMqPublisher> logger) : IRabbitMqPublisher, IAsyncDisposable
{
    private readonly SemaphoreSlim _channelLock = new(1, 1);
    private IConnection? _connection;
    private IChannel? _channel;

    public async Task PublishAsync(
        VideoProcessingRequestedMessage message,
        CancellationToken cancellationToken)
    {
        await _channelLock.WaitAsync(cancellationToken);
        try
        {
            var channel = await GetChannelAsync(cancellationToken);
            var properties = new BasicProperties
            {
                Persistent = true,
                MessageId = message.MessageId.ToString(),
                CorrelationId = message.CorrelationId,
                ContentType = "application/json",
                Type = "VideoProcessingRequested"
            };
            var body = JsonSerializer.SerializeToUtf8Bytes(message);

            await channel.BasicPublishAsync(
                options.Value.Exchange,
                options.Value.RoutingKey,
                mandatory: true,
                properties,
                body,
                cancellationToken);
        }
        catch (Exception)
        {
            try
            {
                await ResetConnectionAsync();
            }
            catch (Exception resetException)
            {
                logger.LogWarning(
                    resetException,
                    "Failed to reset RabbitMQ connection after a publish error.");
            }

            throw;
        }
        finally
        {
            _channelLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _channelLock.WaitAsync();
        try
        {
            await ResetConnectionAsync();
        }
        finally
        {
            _channelLock.Release();
            _channelLock.Dispose();
        }
    }

    private async Task<IChannel> GetChannelAsync(CancellationToken cancellationToken)
    {
        if (_connection?.IsOpen == true && _channel?.IsOpen == true)
        {
            return _channel;
        }

        await ResetConnectionAsync();
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.HostName)
            || string.IsNullOrWhiteSpace(settings.UserName)
            || string.IsNullOrWhiteSpace(settings.Password)
            || settings.Port is < 1 or > 65535)
        {
            throw new InvalidOperationException(
                "RabbitMq:HostName, Port, UserName, and Password must be configured with valid values.");
        }

        var factory = new ConnectionFactory
        {
            HostName = settings.HostName,
            Port = settings.Port,
            UserName = settings.UserName,
            Password = settings.Password,
            VirtualHost = settings.VirtualHost,
            AutomaticRecoveryEnabled = true,
            NetworkRecoveryInterval = TimeSpan.FromSeconds(5)
        };
        var connection = await factory.CreateConnectionAsync(cancellationToken);
        try
        {
            var channel = await connection.CreateChannelAsync(
                new CreateChannelOptions(
                    publisherConfirmationsEnabled: true,
                    publisherConfirmationTrackingEnabled: true),
                cancellationToken);

            await channel.ExchangeDeclareAsync(
                settings.Exchange,
                ExchangeType.Direct,
                durable: true,
                autoDelete: false,
                arguments: null,
                cancellationToken: cancellationToken);
            await channel.QueueDeclareAsync(
                settings.Queue,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: null,
                cancellationToken: cancellationToken);
            await channel.QueueBindAsync(
                settings.Queue,
                settings.Exchange,
                settings.RoutingKey,
                arguments: null,
                cancellationToken: cancellationToken);

            _connection = connection;
            _channel = channel;
            logger.LogInformation(
                "RabbitMQ publisher connected; exchange {Exchange}, queue {Queue}",
                settings.Exchange,
                settings.Queue);
            return channel;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private async Task ResetConnectionAsync()
    {
        var channel = _channel;
        var connection = _connection;
        _channel = null;
        _connection = null;

        try
        {
            if (channel is not null)
            {
                await channel.DisposeAsync();
            }
        }
        finally
        {
            if (connection is not null)
            {
                await connection.DisposeAsync();
            }
        }
    }
}
