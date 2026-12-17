using System.Text.Json;
using AsyncVideoProcessing.Shared.Data;
using AsyncVideoProcessing.Shared.Entities;
using AsyncVideoProcessing.Shared.Messaging;
using MediaApi.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MediaApi.Messaging;

public sealed class OutboxPublisherBackgroundService(
    IServiceScopeFactory scopeFactory,
    IRabbitMqPublisher publisher,
    IOptions<RabbitMqOptions> options,
    ILogger<OutboxPublisherBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.OutboxPublisherEnabled)
        {
            logger.LogInformation("Outbox publisher is disabled by configuration.");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var result = await PublishBatchAsync(stoppingToken);
                if (result.PublishedCount == 0)
                {
                    await Task.Delay(
                        TimeSpan.FromMilliseconds(Math.Clamp(
                            options.Value.PollIntervalMilliseconds,
                            250,
                            60_000)),
                        stoppingToken);
                }
                else if (result.RetryCount > 0)
                {
                    await Task.Delay(GetRetryDelay(result.RetryCount), stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Outbox publisher cycle failed; pending messages will be retried.");
                await Task.Delay(GetRetryDelay(1), stoppingToken);
            }
        }
    }

    private async Task<PublishBatchResult> PublishBatchAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        var batchSize = Math.Clamp(options.Value.BatchSize, 1, 100);
        var messages = await dbContext.OutboxMessages
            .FromSqlInterpolated($"""
                SELECT *
                FROM outbox_messages
                WHERE status = {OutboxStatus.Pending.ToString()}
                ORDER BY created_at, id
                LIMIT {batchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);

        if (messages.Count == 0)
        {
            await transaction.CommitAsync(cancellationToken);
            return new PublishBatchResult(0, 0);
        }

        var publishedCount = 0;
        var retryCount = 0;
        foreach (var outboxMessage in messages)
        {
            VideoProcessingRequestedMessage? message;
            try
            {
                message = JsonSerializer.Deserialize<VideoProcessingRequestedMessage>(outboxMessage.Payload)
                    ?? throw new InvalidDataException(
                        $"Outbox message '{outboxMessage.Id}' contains an empty payload.");
                ValidateMessage(outboxMessage, message);
            }
            catch (Exception exception) when (exception is JsonException or InvalidDataException)
            {
                outboxMessage.Status = OutboxStatus.Failed;
                logger.LogError(
                    exception,
                    "Outbox message {MessageId} has an invalid payload and was marked Failed.",
                    outboxMessage.Id);
                continue;
            }

            try
            {
                await publisher.PublishAsync(message, cancellationToken);
                outboxMessage.Status = OutboxStatus.Published;
                outboxMessage.PublishedAt = DateTimeOffset.UtcNow;
                publishedCount++;
                logger.LogInformation(
                    "Published outbox message {MessageId} for job {JobId}",
                    outboxMessage.Id,
                    message.JobId);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                if (outboxMessage.RetryCount < int.MaxValue)
                {
                    outboxMessage.RetryCount++;
                }

                retryCount = outboxMessage.RetryCount;
                logger.LogWarning(
                    exception,
                    "Publishing outbox message {MessageId} failed; attempt {RetryCount} will be retried.",
                    outboxMessage.Id,
                    outboxMessage.RetryCount);
                break;
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new PublishBatchResult(publishedCount, retryCount);
    }

    private TimeSpan GetRetryDelay(int retryCount)
    {
        var settings = options.Value;
        var exponent = Math.Clamp(retryCount - 1, 0, 20);
        var baseDelay = Math.Clamp(settings.RetryBaseDelaySeconds, 1, 3600);
        var maxDelay = Math.Clamp(settings.RetryMaxDelaySeconds, baseDelay, 3600);
        var delaySeconds = Math.Min(
            baseDelay * Math.Pow(2, exponent),
            maxDelay);
        return TimeSpan.FromSeconds(delaySeconds);
    }

    private static void ValidateMessage(
        OutboxMessage outboxMessage,
        VideoProcessingRequestedMessage message)
    {
        if (message.MessageId != outboxMessage.Id
            || message.JobId == Guid.Empty
            || message.VideoId == Guid.Empty
            || message.TaskType is not "Thumbnail" and not "Metadata"
            || message.CreatedAt == default
            || string.IsNullOrWhiteSpace(message.CorrelationId))
        {
            throw new InvalidDataException(
                $"Outbox message '{outboxMessage.Id}' does not contain a valid processing request.");
        }
    }

    private sealed record PublishBatchResult(int PublishedCount, int RetryCount);
}
