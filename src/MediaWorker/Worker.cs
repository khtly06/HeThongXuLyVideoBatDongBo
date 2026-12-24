using System.Text.Json;
using AsyncVideoProcessing.Shared.Data;
using AsyncVideoProcessing.Shared.Entities;
using AsyncVideoProcessing.Shared.Messaging;
using MediaWorker.Configuration;
using MediaWorker.Processing;
using MediaWorker.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace MediaWorker;

public sealed class Worker(
    IDbContextFactory<MediaDbContext> dbContextFactory,
    IVideoProcessor processor,
    IVideoFileStorage storage,
    IOptions<WorkerOptions> workerOptions,
    IOptions<WorkerRabbitMqOptions> rabbitMqOptions,
    ILogger<Worker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        ValidateOptions();
        await processor.VerifyToolsAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "RabbitMQ consumer stopped; reconnecting shortly.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        var settings = rabbitMqOptions.Value;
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
            NetworkRecoveryInterval = TimeSpan.FromSeconds(5),
            ConsumerDispatchConcurrency = 1
        };
        await using var connection = await factory.CreateConnectionAsync(stoppingToken);
        await using var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(
                publisherConfirmationsEnabled: false,
                publisherConfirmationTrackingEnabled: false,
                consumerDispatchConcurrency: 1),
            stoppingToken);

        await channel.ExchangeDeclareAsync(
            settings.Exchange,
            ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: stoppingToken);
        await channel.QueueDeclareAsync(
            settings.Queue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: stoppingToken);
        await channel.QueueBindAsync(
            settings.Queue,
            settings.Exchange,
            settings.RoutingKey,
            arguments: null,
            cancellationToken: stoppingToken);
        await channel.BasicQosAsync(
            prefetchSize: 0,
            prefetchCount: checked((ushort)Math.Clamp(workerOptions.Value.PrefetchCount, 1, 100)),
            global: false,
            cancellationToken: stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, delivery) =>
        {
            if (stoppingToken.IsCancellationRequested)
            {
                return;
            }

            try
            {
                var message = DeserializeAndValidate(delivery);
                var outcome = await HandleMessageAsync(message, stoppingToken);
                if (outcome.Requeue)
                {
                    await Task.Delay(GetRetryDelay(outcome.AttemptCount), stoppingToken);
                    await channel.BasicNackAsync(
                        delivery.DeliveryTag,
                        multiple: false,
                        requeue: true,
                        stoppingToken);
                }
                else
                {
                    await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, stoppingToken);
                }
            }
            catch (InvalidDataException exception)
            {
                logger.LogError(
                    exception,
                    "Rejecting invalid RabbitMQ message {MessageId}.",
                    delivery.BasicProperties.MessageId);
                await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true, CancellationToken.None);
            }
            catch (Exception exception)
            {
                logger.LogError(
                    exception,
                    "Message {MessageId} processing failed unexpectedly; requeueing.",
                    delivery.BasicProperties.MessageId);
                await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true, stoppingToken);
            }
        };

        var consumerTag = await channel.BasicConsumeAsync(
            settings.Queue,
            autoAck: false,
            consumer,
            stoppingToken);
        logger.LogInformation(
            "Media Worker consuming queue {Queue} with prefetch {PrefetchCount} (consumer {ConsumerTag}).",
            settings.Queue,
            workerOptions.Value.PrefetchCount,
            consumerTag);

        while (!stoppingToken.IsCancellationRequested && connection.IsOpen && channel.IsOpen)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
        }

        if (stoppingToken.IsCancellationRequested)
        {
            await channel.BasicCancelAsync(consumerTag, cancellationToken: CancellationToken.None);
        }
    }

    private async Task<MessageHandlingOutcome> HandleMessageAsync(
        VideoProcessingRequestedMessage message,
        CancellationToken cancellationToken)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var existingJob = await dbContext.Jobs
            .AsNoTracking()
            .SingleOrDefaultAsync(job => job.Id == message.JobId, cancellationToken);
        if (existingJob is null)
        {
            logger.LogWarning("Message references missing job {JobId}; acknowledging it.", message.JobId);
            return new MessageHandlingOutcome(false, 0);
        }

        if (existingJob.VideoId != message.VideoId
            || existingJob.TaskType.ToString() != message.TaskType)
        {
            await MarkFailedAsync(
                message.JobId,
                "RabbitMQ message does not match the persisted job.",
                cancellationToken);
            return new MessageHandlingOutcome(false, existingJob.AttemptCount);
        }

        var now = DateTimeOffset.UtcNow;
        var leaseExpiresAt = now.AddSeconds(workerOptions.Value.LeaseDurationSeconds);
        var claimed = await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE jobs
            SET status = {"Processing"},
                progress = 0,
                attempt_count = attempt_count + 1,
                error_message = NULL,
                started_at = COALESCE(started_at, {now}),
                updated_at = {now},
                lease_expires_at = {leaseExpiresAt}
            WHERE id = {message.JobId}
              AND video_id = {message.VideoId}
              AND task_type = {message.TaskType}
              AND attempt_count < max_attempts
              AND (
                    status IN ({"Pending"}, {"Retry"})
                    OR (status = {"Processing"} AND (lease_expires_at IS NULL OR lease_expires_at <= {now}))
              )
            """, cancellationToken);

        if (claimed == 0)
        {
            return await HandleUnclaimedMessageAsync(message.JobId, cancellationToken);
        }

        var job = await dbContext.Jobs
            .AsNoTracking()
            .Include(item => item.Video)
            .SingleAsync(item => item.Id == message.JobId, cancellationToken);

        try
        {
            var sourcePath = storage.ResolveSourcePath(job.Video.OriginalFilePath);
            if (!File.Exists(sourcePath))
            {
                throw new FileNotFoundException(
                    $"Original video file for video '{job.VideoId}' was not found in storage.",
                    sourcePath);
            }

            var result = await processor.ProcessAsync(
                job.TaskType,
                job.Id,
                sourcePath,
                job.Video.FileSize,
                (progress, token) => UpdateProgressAsync(job.Id, job.AttemptCount, progress, token),
                cancellationToken);
            try
            {
                await SaveCompletionAsync(job.Id, job.AttemptCount, result, cancellationToken);
            }
            catch
            {
                if (result.CreatedOutputAbsolutePath is not null)
                {
                    await storage.DeleteAsync(result.CreatedOutputAbsolutePath);
                }

                throw;
            }

            logger.LogInformation(
                "Completed {TaskType} job {JobId} for video {VideoId}.",
                job.TaskType,
                job.Id,
                job.VideoId);
            return new MessageHandlingOutcome(false, job.AttemptCount);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await ReturnToRetryAsync(
                job.Id,
                job.AttemptCount,
                "Worker is shutting down.",
                CancellationToken.None);
            throw;
        }
        catch (Exception exception)
        {
            var retry = await ReturnToRetryAsync(
                job.Id,
                job.AttemptCount,
                exception.Message,
                cancellationToken);
            logger.LogWarning(
                exception,
                "Job {JobId} attempt {AttemptCount}/{MaxAttempts} failed; status is {Status}.",
                job.Id,
                job.AttemptCount + 1,
                job.MaxAttempts,
                retry ? ProcessingJobStatus.Retry : ProcessingJobStatus.Failed);
            return new MessageHandlingOutcome(retry, job.AttemptCount);
        }
    }

    private async Task<MessageHandlingOutcome> HandleUnclaimedMessageAsync(
        Guid jobId,
        CancellationToken cancellationToken)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var job = await dbContext.Jobs.AsNoTracking().SingleOrDefaultAsync(
            item => item.Id == jobId,
            cancellationToken);
        if (job is null
            || job.Status is ProcessingJobStatus.Completed or ProcessingJobStatus.Failed or ProcessingJobStatus.Cancelled)
        {
            return new MessageHandlingOutcome(false, 0);
        }

        if (job.Status == ProcessingJobStatus.Processing
            && job.LeaseExpiresAt > DateTimeOffset.UtcNow)
        {
            logger.LogInformation(
                "Job {JobId} is already claimed until {LeaseExpiresAt}; retaining RabbitMQ message for redelivery.",
                jobId,
                job.LeaseExpiresAt);
            return new MessageHandlingOutcome(true, job.AttemptCount);
        }

        if (job.AttemptCount >= job.MaxAttempts)
        {
            await MarkFailedAsync(
                jobId,
                "Maximum processing attempts reached before the job could be claimed.",
                cancellationToken);
            return new MessageHandlingOutcome(false, job.AttemptCount);
        }

        logger.LogWarning(
            "Job {JobId} could not be claimed from status {Status}; retaining message for retry.",
            jobId,
            job.Status);
        return new MessageHandlingOutcome(true, job.AttemptCount);
    }

    private async Task SaveCompletionAsync(
        Guid jobId,
        int attemptCount,
        VideoProcessingResult result,
        CancellationToken cancellationToken)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var job = await dbContext.Jobs
            .Include(item => item.Video)
            .SingleOrDefaultAsync(
                item => item.Id == jobId
                    && item.Status == ProcessingJobStatus.Processing
                    && item.AttemptCount == attemptCount,
                cancellationToken);
        if (job is null || job.LeaseExpiresAt <= DateTimeOffset.UtcNow)
        {
            throw new InvalidOperationException(
                $"Job '{jobId}' lost its processing lease before results could be committed.");
        }

        var now = DateTimeOffset.UtcNow;
        job.Status = ProcessingJobStatus.Completed;
        job.Progress = 100;
        job.CompletedAt = now;
        job.UpdatedAt = now;
        job.LeaseExpiresAt = null;
        job.ErrorMessage = null;
        if (result.Metadata is not null)
        {
            job.Video.Duration = result.Metadata.DurationSeconds;
            job.Video.Width = result.Metadata.Width;
            job.Video.Height = result.Metadata.Height;
        }

        dbContext.JobResults.Add(new JobResult
        {
            Id = Guid.NewGuid(),
            JobId = jobId,
            ResultType = result.ResultType,
            OutputFilePath = result.OutputFilePath,
            ResultData = result.ResultData,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task UpdateProgressAsync(
        Guid jobId,
        int attemptCount,
        int progress,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var updated = await dbContext.Jobs
            .Where(job => job.Id == jobId
                && job.Status == ProcessingJobStatus.Processing
                && job.AttemptCount == attemptCount
                && job.LeaseExpiresAt > now)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(job => job.Progress, Math.Clamp(progress, 0, 99))
                    .SetProperty(job => job.UpdatedAt, now)
                    .SetProperty(
                        job => job.LeaseExpiresAt,
                        now.AddSeconds(workerOptions.Value.LeaseDurationSeconds)),
                cancellationToken);
        if (updated != 1)
        {
            throw new InvalidOperationException($"Job '{jobId}' lost its processing lease.");
        }
    }

    private async Task<bool> ReturnToRetryAsync(
        Guid jobId,
        int attemptCount,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var job = await dbContext.Jobs.SingleOrDefaultAsync(
            item => item.Id == jobId
                && item.Status == ProcessingJobStatus.Processing
                && item.AttemptCount == attemptCount,
            cancellationToken);
        if (job is null)
        {
            return true;
        }

        var retry = job.AttemptCount < job.MaxAttempts;
        var now = DateTimeOffset.UtcNow;
        job.Status = retry ? ProcessingJobStatus.Retry : ProcessingJobStatus.Failed;
        job.Progress = 0;
        job.ErrorMessage = errorMessage.Length > 2_000 ? errorMessage[..2_000] : errorMessage;
        job.CompletedAt = retry ? null : now;
        job.UpdatedAt = now;
        job.LeaseExpiresAt = null;
        await dbContext.SaveChangesAsync(cancellationToken);
        return retry;
    }

    private async Task MarkFailedAsync(
        Guid jobId,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        await dbContext.Jobs
            .Where(job => job.Id == jobId
                && (job.Status == ProcessingJobStatus.Pending || job.Status == ProcessingJobStatus.Retry))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(job => job.Status, ProcessingJobStatus.Failed)
                    .SetProperty(job => job.ErrorMessage, errorMessage)
                    .SetProperty(job => job.CompletedAt, now)
                    .SetProperty(job => job.UpdatedAt, now)
                    .SetProperty(job => job.LeaseExpiresAt, (DateTimeOffset?)null)
                    .SetProperty(job => job.Progress, 0),
                cancellationToken);
    }

    private TimeSpan GetRetryDelay(int attemptCount)
    {
        var settings = workerOptions.Value;
        var baseDelay = Math.Clamp(settings.RetryBaseDelaySeconds, 1, 3_600);
        var maxDelay = Math.Clamp(settings.RetryMaxDelaySeconds, baseDelay, 3_600);
        var exponent = Math.Clamp(attemptCount - 1, 0, 20);
        return TimeSpan.FromSeconds(Math.Min(baseDelay * Math.Pow(2, exponent), maxDelay));
    }

    private void ValidateOptions()
    {
        var worker = workerOptions.Value;
        if (string.IsNullOrWhiteSpace(worker.FfmpegPath)
            || string.IsNullOrWhiteSpace(worker.FfprobePath)
            || worker.LeaseDurationSeconds <= (long)worker.ProcessingTimeoutSeconds * 2 + 30)
        {
            throw new InvalidOperationException(
                "Configure FFmpeg/FFprobe paths and a lease duration greater than twice the processing timeout.");
        }
    }

    private static VideoProcessingRequestedMessage DeserializeAndValidate(BasicDeliverEventArgs delivery)
    {
        VideoProcessingRequestedMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<VideoProcessingRequestedMessage>(delivery.Body.Span);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("RabbitMQ message body is not a valid processing request.", exception);
        }

        if (message is null
            || message.MessageId == Guid.Empty
            || message.JobId == Guid.Empty
            || message.VideoId == Guid.Empty
            || message.TaskType is not "Thumbnail" and not "Metadata"
            || message.CreatedAt == default
            || string.IsNullOrWhiteSpace(message.CorrelationId)
            || !string.Equals(
                delivery.BasicProperties.MessageId,
                message.MessageId.ToString(),
                StringComparison.OrdinalIgnoreCase)
            || !string.Equals(
                delivery.BasicProperties.CorrelationId,
                message.CorrelationId,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException("RabbitMQ message properties or payload fields are invalid.");
        }

        return message;
    }

    private sealed record MessageHandlingOutcome(bool Requeue, int AttemptCount);
}
