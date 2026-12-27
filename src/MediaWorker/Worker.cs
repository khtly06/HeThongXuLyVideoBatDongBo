using System.Text.Json;
using System.Globalization;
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
            ClientProvidedName = $"MediaWorker-{settings.Queue}",
            AutomaticRecoveryEnabled = true,
            NetworkRecoveryInterval = TimeSpan.FromSeconds(5),
            ConsumerDispatchConcurrency = 1
        };
        await using var connection = await factory.CreateConnectionAsync(stoppingToken);
        await using var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(
                publisherConfirmationsEnabled: true,
                publisherConfirmationTrackingEnabled: true,
                consumerDispatchConcurrency: 1),
            stoppingToken);

        await channel.ExchangeDeclareAsync(settings.Exchange, ExchangeType.Direct, durable: true, cancellationToken: stoppingToken);
        await channel.ExchangeDeclareAsync(settings.RetryExchange, ExchangeType.Direct, durable: true, cancellationToken: stoppingToken);
        await channel.ExchangeDeclareAsync(settings.DeadLetterExchange, ExchangeType.Direct, durable: true, cancellationToken: stoppingToken);
        await channel.QueueDeclareAsync(
            settings.Queue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: stoppingToken);
        var retryArguments = new Dictionary<string, object?>
        {
            ["x-queue-type"] = "quorum",
            ["x-dead-letter-exchange"] = settings.Exchange,
            ["x-dead-letter-routing-key"] = settings.RoutingKey,
            ["x-dead-letter-strategy"] = "at-least-once",
            ["x-overflow"] = "reject-publish"
        };
        await channel.QueueDeclareAsync(
            settings.RetryQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: retryArguments,
            cancellationToken: stoppingToken);
        await channel.QueueDeclareAsync(
            settings.DeadLetterQueue,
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
        await channel.QueueBindAsync(
            settings.RetryQueue,
            settings.RetryExchange,
            settings.RetryRoutingKey,
            arguments: null,
            cancellationToken: stoppingToken);
        await channel.QueueBindAsync(
            settings.DeadLetterQueue,
            settings.DeadLetterExchange,
            settings.DeadLetterRoutingKey,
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

            using var messageScope = logger.BeginScope(new Dictionary<string, object?>
            {
                ["MessageId"] = delivery.BasicProperties.MessageId,
                ["CorrelationId"] = delivery.BasicProperties.CorrelationId
            });
            logger.LogInformation("Worker received RabbitMQ delivery.");
            Guid? messageJobId = null;
            try
            {
                var message = DeserializeAndValidate(delivery);
                messageJobId = message.JobId;
                using (logger.BeginScope(new Dictionary<string, object?>
                {
                    ["JobId"] = message.JobId
                }))
                {
                    var outcome = await HandleMessageAsync(message, stoppingToken);
                    switch (outcome.Disposition)
                    {
                        case MessageDisposition.Acknowledge:
                            await AcknowledgeAsync(channel, delivery, stoppingToken);
                            break;
                        case MessageDisposition.Retry:
                            await PublishRetryAndAcknowledgeAsync(
                                channel,
                                delivery,
                                GetRetryDelay(outcome.AttemptCount),
                                incrementInfrastructureRetry: false,
                                stoppingToken);
                            break;
                        case MessageDisposition.Defer:
                            await PublishRetryAndAcknowledgeAsync(
                                channel,
                                delivery,
                                outcome.Delay,
                                incrementInfrastructureRetry: false,
                                stoppingToken);
                            break;
                        case MessageDisposition.DeadLetter:
                            await PublishDeadLetterAndAcknowledgeAsync(
                                channel,
                                delivery,
                                outcome.Reason,
                                stoppingToken);
                            break;
                    }
                }
            }
            catch (InvalidDataException exception)
            {
                logger.LogError(
                    exception,
                    "Invalid RabbitMQ message for job {JobId}; routing to dead-letter queue.",
                    messageJobId);
                try
                {
                    await PublishDeadLetterAndAcknowledgeAsync(
                        channel,
                        delivery,
                        exception.Message,
                        stoppingToken);
                }
                catch (Exception publishException)
                {
                    logger.LogError(
                        publishException,
                        "Could not confirm dead-letter publish; retaining invalid delivery for redelivery.");
                    await NackForRedeliveryAsync(
                        channel,
                        delivery,
                        stoppingToken.IsCancellationRequested ? CancellationToken.None : stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                await NackForRedeliveryAsync(channel, delivery, CancellationToken.None);
            }
            catch (Exception exception)
            {
                logger.LogError(
                    exception,
                    "Message handling failed for job {JobId}; scheduling bounded infrastructure retry.",
                    messageJobId);
                try
                {
                    await RouteInfrastructureFailureAsync(
                        channel,
                        delivery,
                        exception.Message,
                        stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    await NackForRedeliveryAsync(channel, delivery, CancellationToken.None);
                }
                catch (Exception publishException)
                {
                    logger.LogError(
                        publishException,
                        "Could not confirm retry/dead-letter publish; retaining delivery for redelivery.");
                    await NackForRedeliveryAsync(channel, delivery, stoppingToken);
                }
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
        logger.LogInformation(
            "Worker recovery topology ready: retry queue {RetryQueue}, dead-letter queue {DeadLetterQueue}.",
            settings.RetryQueue,
            settings.DeadLetterQueue);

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
            logger.LogWarning("Message references a missing job; routing to dead-letter queue.");
            return MessageHandlingOutcome.DeadLetter("Referenced job does not exist.");
        }

        logger.LogInformation("Worker received job in status {Status}.", existingJob.Status);
        if (existingJob.VideoId != message.VideoId
            || existingJob.TaskType.ToString() != message.TaskType)
        {
            await MarkFailedAsync(
                message.JobId,
                "RabbitMQ message does not match the persisted job.",
                cancellationToken);
            return MessageHandlingOutcome.DeadLetter("Message does not match the persisted job.");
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

        using var processingSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var leaseTask = MaintainLeaseAsync(job.Id, job.AttemptCount, processingSource);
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
                processingSource.Token);
            try
            {
                await SaveCompletionAsync(job.Id, job.AttemptCount, result, processingSource.Token);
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
            return MessageHandlingOutcome.Acknowledge;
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
            if (exception is InvalidDataException or NotSupportedException)
            {
                await MarkClaimFailedAsync(job.Id, job.AttemptCount, exception.Message, CancellationToken.None);
                logger.LogError(
                    exception,
                    "Permanent processing error for job attempt {AttemptCount}; routing to dead-letter queue.",
                    job.AttemptCount);
                return MessageHandlingOutcome.DeadLetter(exception.Message);
            }

            var retry = await ReturnToRetryAsync(
                job.Id,
                job.AttemptCount,
                exception.Message,
                CancellationToken.None);
            logger.LogWarning(
                exception,
                "Job attempt {AttemptCount}/{MaxAttempts} failed; status is {Status}.",
                job.AttemptCount,
                job.MaxAttempts,
                retry ? ProcessingJobStatus.Retry : ProcessingJobStatus.Failed);
            return retry
                ? MessageHandlingOutcome.Retry(job.AttemptCount)
                : MessageHandlingOutcome.DeadLetter("Maximum job processing attempts reached.");
        }
        finally
        {
            processingSource.Cancel();
            try
            {
                await leaseTask;
            }
            catch (OperationCanceledException) when (processingSource.IsCancellationRequested)
            {
            }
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
        if (job is null)
        {
            return MessageHandlingOutcome.DeadLetter("Referenced job does not exist.");
        }

        if (job.Status is ProcessingJobStatus.Completed or ProcessingJobStatus.Cancelled)
        {
            return MessageHandlingOutcome.Acknowledge;
        }

        if (job.Status == ProcessingJobStatus.Failed)
        {
            return MessageHandlingOutcome.DeadLetter(
                job.ErrorMessage ?? "Job has already failed.");
        }

        if (job.Status == ProcessingJobStatus.Processing
            && job.LeaseExpiresAt > DateTimeOffset.UtcNow)
        {
            logger.LogInformation(
                "Job is already claimed until {LeaseExpiresAt}; delaying duplicate delivery.",
                job.LeaseExpiresAt);
            return MessageHandlingOutcome.Defer(
                job.LeaseExpiresAt.Value - DateTimeOffset.UtcNow);
        }

        if (job.AttemptCount >= job.MaxAttempts)
        {
            if (job.Status == ProcessingJobStatus.Processing)
            {
                await MarkExpiredClaimFailedAsync(
                    jobId,
                    "Maximum processing attempts reached before the expired lease could be recovered.",
                    cancellationToken);
            }
            else
            {
                await MarkFailedAsync(
                    jobId,
                    "Maximum processing attempts reached before the job could be claimed.",
                    cancellationToken);
            }

            return MessageHandlingOutcome.DeadLetter("Maximum job processing attempts reached.");
        }

        logger.LogWarning(
            "Recovering unclaimed job from status {Status} with attempt {AttemptCount}.",
            job.Status,
            job.AttemptCount);
        return MessageHandlingOutcome.Retry(job.AttemptCount);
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

    private async Task MarkClaimFailedAsync(
        Guid jobId,
        int attemptCount,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await dbContext.Jobs
            .Where(job => job.Id == jobId
                && job.Status == ProcessingJobStatus.Processing
                && job.AttemptCount == attemptCount)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(job => job.Status, ProcessingJobStatus.Failed)
                    .SetProperty(job => job.Progress, 0)
                    .SetProperty(job => job.ErrorMessage, TruncateError(errorMessage))
                    .SetProperty(job => job.CompletedAt, now)
                    .SetProperty(job => job.UpdatedAt, now)
                    .SetProperty(job => job.LeaseExpiresAt, (DateTimeOffset?)null),
                cancellationToken);
    }

    private async Task MarkExpiredClaimFailedAsync(
        Guid jobId,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await dbContext.Jobs
            .Where(job => job.Id == jobId
                && job.Status == ProcessingJobStatus.Processing
                && job.AttemptCount >= job.MaxAttempts
                && (job.LeaseExpiresAt == null || job.LeaseExpiresAt <= now))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(job => job.Status, ProcessingJobStatus.Failed)
                    .SetProperty(job => job.Progress, 0)
                    .SetProperty(job => job.ErrorMessage, TruncateError(errorMessage))
                    .SetProperty(job => job.CompletedAt, now)
                    .SetProperty(job => job.UpdatedAt, now)
                    .SetProperty(job => job.LeaseExpiresAt, (DateTimeOffset?)null),
                cancellationToken);
    }

    private async Task MaintainLeaseAsync(
        Guid jobId,
        int attemptCount,
        CancellationTokenSource processingSource)
    {
        var intervalSeconds = Math.Max(1, workerOptions.Value.LeaseDurationSeconds / 3);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(intervalSeconds));
        try
        {
            while (await timer.WaitForNextTickAsync(processingSource.Token))
            {
                var now = DateTimeOffset.UtcNow;
                await using var dbContext = await dbContextFactory.CreateDbContextAsync(processingSource.Token);
                var updated = await dbContext.Jobs
                    .Where(job => job.Id == jobId
                        && job.Status == ProcessingJobStatus.Processing
                        && job.AttemptCount == attemptCount
                        && job.LeaseExpiresAt > now)
                    .ExecuteUpdateAsync(
                        setters => setters
                            .SetProperty(
                                job => job.LeaseExpiresAt,
                                now.AddSeconds(workerOptions.Value.LeaseDurationSeconds))
                            .SetProperty(job => job.UpdatedAt, now),
                        processingSource.Token);
                if (updated != 1)
                {
                    throw new InvalidOperationException(
                        $"Worker lost the lease for job '{jobId}' attempt {attemptCount}.");
                }

                logger.LogDebug("Renewed processing lease until {LeaseExpiresAt}.",
                    now.AddSeconds(workerOptions.Value.LeaseDurationSeconds));
            }
        }
        catch (OperationCanceledException) when (processingSource.IsCancellationRequested)
        {
        }
        catch
        {
            processingSource.Cancel();
            throw;
        }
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
                    .SetProperty(job => job.ErrorMessage, TruncateError(errorMessage))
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

    private async Task RouteInfrastructureFailureAsync(
        IChannel channel,
        BasicDeliverEventArgs delivery,
        string failureReason,
        CancellationToken cancellationToken)
    {
        var retryCount = ReadInfrastructureRetryCount(delivery.BasicProperties.Headers);
        var maxRetries = Math.Clamp(workerOptions.Value.MaxInfrastructureRetries, 1, 100);
        if (retryCount >= maxRetries)
        {
            logger.LogError(
                "Infrastructure retry limit {MaxRetries} reached; routing message to dead-letter queue.",
                maxRetries);
            await PublishDeadLetterAndAcknowledgeAsync(
                channel,
                delivery,
                $"Infrastructure retry limit ({maxRetries}) reached: {failureReason}",
                cancellationToken);
            return;
        }

        await PublishRetryAndAcknowledgeAsync(
            channel,
            delivery,
            GetRetryDelay(retryCount + 1),
            incrementInfrastructureRetry: true,
            cancellationToken);
        logger.LogWarning(
            "Scheduled infrastructure retry {RetryCount}/{MaxRetries}.",
            retryCount + 1,
            maxRetries);
    }

    private async Task PublishRetryAndAcknowledgeAsync(
        IChannel channel,
        BasicDeliverEventArgs delivery,
        TimeSpan delay,
        bool incrementInfrastructureRetry,
        CancellationToken cancellationToken)
    {
        var sourceHeaders = delivery.BasicProperties.Headers;
        var headers = sourceHeaders is null
            ? new Dictionary<string, object?>()
            : new Dictionary<string, object?>(sourceHeaders);
        var retryCount = ReadInfrastructureRetryCount(sourceHeaders);
        if (incrementInfrastructureRetry)
        {
            headers["x-worker-infrastructure-retry-count"] = (long)(retryCount + 1);
        }

        var properties = CopyProperties(
            delivery.BasicProperties,
            headers,
            Math.Max(1, (long)Math.Ceiling(delay.TotalMilliseconds)).ToString(CultureInfo.InvariantCulture));
        var settings = rabbitMqOptions.Value;
        await channel.BasicPublishAsync(
            settings.RetryExchange,
            settings.RetryRoutingKey,
            mandatory: true,
            properties,
            delivery.Body,
            cancellationToken);
        logger.LogInformation(
            "Retry message confirmed by RabbitMQ; delay {DelayMilliseconds} ms, infrastructure retry {RetryCount}.",
            (long)Math.Ceiling(delay.TotalMilliseconds),
            incrementInfrastructureRetry ? retryCount + 1 : retryCount);
        await AcknowledgeAsync(channel, delivery, cancellationToken);
    }

    private async Task PublishDeadLetterAndAcknowledgeAsync(
        IChannel channel,
        BasicDeliverEventArgs delivery,
        string reason,
        CancellationToken cancellationToken)
    {
        var sourceHeaders = delivery.BasicProperties.Headers;
        var headers = sourceHeaders is null
            ? new Dictionary<string, object?>()
            : new Dictionary<string, object?>(sourceHeaders);
        headers["x-dead-letter-reason"] = TruncateError(reason);
        var properties = CopyProperties(delivery.BasicProperties, headers, expiration: null);
        var settings = rabbitMqOptions.Value;
        await channel.BasicPublishAsync(
            settings.DeadLetterExchange,
            settings.DeadLetterRoutingKey,
            mandatory: true,
            properties,
            delivery.Body,
            cancellationToken);
        logger.LogError(
            "Dead-letter message confirmed by RabbitMQ: {Reason}.",
            reason);
        await AcknowledgeAsync(channel, delivery, cancellationToken);
    }

    private async Task AcknowledgeAsync(
        IChannel channel,
        BasicDeliverEventArgs delivery,
        CancellationToken cancellationToken)
    {
        await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, cancellationToken);
        logger.LogInformation("RabbitMQ delivery ACKed.");
    }

    private async Task NackForRedeliveryAsync(
        IChannel channel,
        BasicDeliverEventArgs delivery,
        CancellationToken cancellationToken)
    {
        await channel.BasicNackAsync(
            delivery.DeliveryTag,
            multiple: false,
            requeue: true,
            cancellationToken);
        logger.LogWarning("RabbitMQ delivery NACKed with requeue because a confirmed handoff was not possible.");
    }

    private static BasicProperties CopyProperties(
        IReadOnlyBasicProperties source,
        IDictionary<string, object?> headers,
        string? expiration) =>
        new()
        {
            Persistent = true,
            MessageId = source.MessageId,
            CorrelationId = source.CorrelationId,
            ContentType = source.ContentType,
            ContentEncoding = source.ContentEncoding,
            Type = source.Type,
            AppId = source.AppId,
            Headers = headers,
            Expiration = expiration
        };

    private static int ReadInfrastructureRetryCount(IDictionary<string, object?>? headers)
    {
        if (headers is null
            || !headers.TryGetValue("x-worker-infrastructure-retry-count", out var value))
        {
            return 0;
        }

        return value switch
        {
            byte number => number,
            short number => number < 0 ? 0 : number,
            int number => Math.Max(0, number),
            long number => (int)Math.Clamp(number, 0, int.MaxValue),
            byte[] bytes when int.TryParse(
                System.Text.Encoding.UTF8.GetString(bytes),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var parsed) => Math.Max(0, parsed),
            _ => int.MaxValue
        };
    }

    private static string TruncateError(string message) =>
        message.Length > 2_000 ? message[..2_000] : message;

    private void ValidateOptions()
    {
        var worker = workerOptions.Value;
        var rabbit = rabbitMqOptions.Value;
        if (string.IsNullOrWhiteSpace(worker.FfmpegPath)
            || string.IsNullOrWhiteSpace(worker.FfprobePath)
            || worker.LeaseDurationSeconds <= (long)Math.Clamp(worker.ProcessingTimeoutSeconds, 10, 86_400) * 2 + 30
            || worker.MaxInfrastructureRetries < 1
            || string.IsNullOrWhiteSpace(rabbit.Exchange)
            || string.IsNullOrWhiteSpace(rabbit.Queue)
            || string.IsNullOrWhiteSpace(rabbit.RoutingKey)
            || string.IsNullOrWhiteSpace(rabbit.RetryExchange)
            || string.IsNullOrWhiteSpace(rabbit.RetryQueue)
            || string.IsNullOrWhiteSpace(rabbit.RetryRoutingKey)
            || string.IsNullOrWhiteSpace(rabbit.DeadLetterExchange)
            || string.IsNullOrWhiteSpace(rabbit.DeadLetterQueue)
            || string.IsNullOrWhiteSpace(rabbit.DeadLetterRoutingKey))
        {
            throw new InvalidOperationException(
                "Configure FFmpeg/FFprobe paths, queue topology, a positive retry limit, and a lease duration greater than twice the processing timeout.");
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

    private enum MessageDisposition
    {
        Acknowledge,
        Retry,
        Defer,
        DeadLetter
    }

    private sealed record MessageHandlingOutcome(
        MessageDisposition Disposition,
        int AttemptCount = 0,
        TimeSpan Delay = default,
        string Reason = "")
    {
        public static MessageHandlingOutcome Acknowledge { get; } =
            new(MessageDisposition.Acknowledge);

        public static MessageHandlingOutcome Retry(int attemptCount) =>
            new(MessageDisposition.Retry, attemptCount);

        public static MessageHandlingOutcome Defer(TimeSpan delay) =>
            new(MessageDisposition.Defer, Delay: delay > TimeSpan.Zero ? delay : TimeSpan.FromSeconds(1));

        public static MessageHandlingOutcome DeadLetter(string reason) =>
            new(MessageDisposition.DeadLetter, Reason: reason);
    }
}
