using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AsyncVideoProcessing.Shared.Data;
using AsyncVideoProcessing.Shared.Entities;
using AsyncVideoProcessing.Shared.Messaging;
using MediaWorker.Configuration;
using MediaWorker.Processing;
using MediaWorker.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace MediaDatabase.IntegrationTests;

public sealed class MediaWorkerEndToEndTests
{
    [Theory]
    [InlineData(ProcessingTaskType.Metadata)]
    [InlineData(ProcessingTaskType.Thumbnail)]
    public async Task Worker_consumes_real_video_job_and_persists_result(ProcessingTaskType taskType)
    {
        var fixture = await WorkerFixture.CreateAsync();
        try
        {
            var video = await fixture.CreateVideoAsync(includeVideoFile: true);
            var job = await fixture.CreateJobAsync(video.Id, taskType);
            await fixture.PublishAsync(job);
            await fixture.WaitForStatusAsync(job.Id, ProcessingJobStatus.Completed, TimeSpan.FromSeconds(45));

            await using var dbContext = await fixture.DbContextFactory.CreateDbContextAsync();
            var completedJob = await dbContext.Jobs
                .Include(item => item.Results)
                .Include(item => item.Video)
                .SingleAsync(item => item.Id == job.Id);
            Assert.Equal(100, completedJob.Progress);
            Assert.Equal(1, completedJob.AttemptCount);
            Assert.NotNull(completedJob.CompletedAt);
            Assert.Single(completedJob.Results);

            var result = completedJob.Results.Single();
            Assert.Equal(taskType.ToString(), result.ResultType);
            if (taskType == ProcessingTaskType.Thumbnail)
            {
                Assert.NotNull(result.OutputFilePath);
                var outputPath = fixture.Storage.ResolveSourcePath(result.OutputFilePath);
                Assert.True(File.Exists(outputPath));
                Assert.True(new FileInfo(outputPath).Length > 0);
            }
            else
            {
                Assert.Null(result.OutputFilePath);
                using var metadata = JsonDocument.Parse(result.ResultData!);
                Assert.True(metadata.RootElement.GetProperty(nameof(VideoMetadata.DurationSeconds)).GetDouble() > 0);
                Assert.Equal(320, metadata.RootElement.GetProperty(nameof(VideoMetadata.Width)).GetInt32());
                Assert.Equal(240, metadata.RootElement.GetProperty(nameof(VideoMetadata.Height)).GetInt32());
                Assert.True(metadata.RootElement.GetProperty(nameof(VideoMetadata.FileSizeBytes)).GetInt64() > 0);
                Assert.Equal(
                    "mpeg4",
                    metadata.RootElement.GetProperty(nameof(VideoMetadata.VideoCodec)).GetString());
                Assert.Equal(
                    "aac",
                    metadata.RootElement.GetProperty(nameof(VideoMetadata.AudioCodec)).GetString());
                Assert.NotEmpty(metadata.RootElement.GetProperty(nameof(VideoMetadata.FrameRate)).GetString()!);
                Assert.Contains(
                    "mp4",
                    metadata.RootElement.GetProperty(nameof(VideoMetadata.Format)).GetString());
                Assert.Equal(320, completedJob.Video.Width);
                Assert.Equal(240, completedJob.Video.Height);
                Assert.True(completedJob.Video.Duration > 0);
            }

            await fixture.WaitForQueueToDrainAsync();
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    [Fact]
    public async Task Worker_marks_missing_source_as_failed_and_acknowledges_message()
    {
        var fixture = await WorkerFixture.CreateAsync();
        try
        {
            var video = await fixture.CreateVideoAsync(includeVideoFile: false);
            var job = await fixture.CreateJobAsync(video.Id, ProcessingTaskType.Metadata, maxAttempts: 1);
            await fixture.PublishAsync(job);
            await fixture.WaitForStatusAsync(job.Id, ProcessingJobStatus.Failed, TimeSpan.FromSeconds(20));
            Assert.Contains("not found", (await fixture.ReadJobAsync(job.Id)).ErrorMessage);
            await fixture.WaitForQueueMessageCountAsync(fixture.DeadLetterQueue, 1, TimeSpan.FromSeconds(10));
            await fixture.WaitForQueueToDrainAsync();
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    [Fact]
    public async Task Worker_retries_failed_attempt_when_source_becomes_available()
    {
        var fixture = await WorkerFixture.CreateAsync();
        try
        {
            var video = await fixture.CreateVideoAsync(includeVideoFile: false);
            var job = await fixture.CreateJobAsync(video.Id, ProcessingTaskType.Metadata, maxAttempts: 2);
            await fixture.PublishAsync(job);
            await fixture.WaitForStatusAsync(job.Id, ProcessingJobStatus.Retry, TimeSpan.FromSeconds(15));
            await fixture.CreateSourceVideoAsync(video.Id);
            await fixture.WaitForStatusAsync(job.Id, ProcessingJobStatus.Completed, TimeSpan.FromSeconds(20));

            var completedJob = await fixture.ReadJobAsync(job.Id);
            Assert.Equal(2, completedJob.AttemptCount);
            Assert.Null(completedJob.ErrorMessage);
            await fixture.WaitForQueueToDrainAsync();
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    [Fact]
    public async Task Worker_acknowledges_duplicate_message_without_processing_job_twice()
    {
        var fixture = await WorkerFixture.CreateAsync();
        try
        {
            var video = await fixture.CreateVideoAsync(includeVideoFile: true);
            var job = await fixture.CreateJobAsync(video.Id, ProcessingTaskType.Metadata);
            await fixture.PublishAsync(job);
            await fixture.PublishAsync(job);
            await fixture.WaitForStatusAsync(job.Id, ProcessingJobStatus.Completed, TimeSpan.FromSeconds(20));
            await fixture.WaitForQueueToDrainAsync();

            await using var dbContext = await fixture.DbContextFactory.CreateDbContextAsync();
            var completedJob = await dbContext.Jobs
                .Include(item => item.Results)
                .SingleAsync(item => item.Id == job.Id);
            Assert.Equal(1, completedJob.AttemptCount);
            Assert.Single(completedJob.Results);
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    [Fact]
    public async Task Worker_marks_ffprobe_failure_as_failed_without_fabricating_result()
    {
        var fixture = await WorkerFixture.CreateAsync();
        try
        {
            var video = await fixture.CreateVideoAsync(includeVideoFile: true, invalidMedia: true);
            var job = await fixture.CreateJobAsync(video.Id, ProcessingTaskType.Metadata, maxAttempts: 1);
            await fixture.PublishAsync(job);
            await fixture.WaitForStatusAsync(job.Id, ProcessingJobStatus.Failed, TimeSpan.FromSeconds(20));

            await using var dbContext = await fixture.DbContextFactory.CreateDbContextAsync();
            var failedJob = await dbContext.Jobs
                .Include(item => item.Results)
                .SingleAsync(item => item.Id == job.Id);
            Assert.NotNull(failedJob.ErrorMessage);
            Assert.Empty(failedJob.Results);
            await fixture.WaitForQueueMessageCountAsync(fixture.DeadLetterQueue, 1, TimeSpan.FromSeconds(10));
            await fixture.WaitForQueueToDrainAsync();
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    [Fact]
    public async Task Worker_marks_ffmpeg_output_failure_as_failed_without_fabricating_result()
    {
        var fixture = await WorkerFixture.CreateAsync();
        try
        {
            var video = await fixture.CreateVideoAsync(includeVideoFile: true);
            var job = await fixture.CreateJobAsync(video.Id, ProcessingTaskType.Thumbnail, maxAttempts: 1);
            Directory.CreateDirectory(fixture.Storage.CreateThumbnailPath(job.Id));
            await fixture.PublishAsync(job);
            await fixture.WaitForStatusAsync(job.Id, ProcessingJobStatus.Failed, TimeSpan.FromSeconds(20));

            await using var dbContext = await fixture.DbContextFactory.CreateDbContextAsync();
            var failedJob = await dbContext.Jobs
                .Include(item => item.Results)
                .SingleAsync(item => item.Id == job.Id);
            Assert.NotNull(failedJob.ErrorMessage);
            Assert.Empty(failedJob.Results);
            await fixture.WaitForQueueMessageCountAsync(fixture.DeadLetterQueue, 1, TimeSpan.FromSeconds(10));
            await fixture.WaitForQueueToDrainAsync();
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    [Fact]
    public async Task Worker_recovers_job_after_lease_expires()
    {
        var fixture = await WorkerFixture.CreateAsync();
        try
        {
            var video = await fixture.CreateVideoAsync(includeVideoFile: true);
            var job = await fixture.CreateJobAsync(
                video.Id,
                ProcessingTaskType.Metadata,
                maxAttempts: 3,
                status: ProcessingJobStatus.Processing,
                attemptCount: 1,
                leaseExpiresAt: DateTimeOffset.UtcNow.AddSeconds(-1));
            await fixture.PublishAsync(job);
            await fixture.WaitForStatusAsync(job.Id, ProcessingJobStatus.Completed, TimeSpan.FromSeconds(30));

            var completed = await fixture.ReadJobAsync(job.Id);
            Assert.Equal(2, completed.AttemptCount);
            Assert.Null(completed.LeaseExpiresAt);
            await fixture.WaitForQueueToDrainAsync();
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    [Fact]
    public async Task Worker_dead_letters_expired_lease_after_maximum_attempts()
    {
        var fixture = await WorkerFixture.CreateAsync();
        try
        {
            var video = await fixture.CreateVideoAsync(includeVideoFile: false);
            var job = await fixture.CreateJobAsync(
                video.Id,
                ProcessingTaskType.Metadata,
                maxAttempts: 1,
                status: ProcessingJobStatus.Processing,
                attemptCount: 1,
                leaseExpiresAt: DateTimeOffset.UtcNow.AddSeconds(-1));
            await fixture.PublishAsync(job);
            await fixture.WaitForStatusAsync(job.Id, ProcessingJobStatus.Failed, TimeSpan.FromSeconds(15));
            Assert.Contains("Maximum processing attempts", (await fixture.ReadJobAsync(job.Id)).ErrorMessage);
            await fixture.WaitForQueueMessageCountAsync(fixture.DeadLetterQueue, 1, TimeSpan.FromSeconds(10));
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    [Fact]
    public async Task Worker_routes_invalid_message_to_dead_letter_queue()
    {
        var fixture = await WorkerFixture.CreateAsync();
        try
        {
            await fixture.PublishRawAsync("{not-json}");
            await fixture.WaitForQueueMessageCountAsync(fixture.DeadLetterQueue, 1, TimeSpan.FromSeconds(10));
            await fixture.WaitForQueueToDrainAsync();
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    [Fact]
    public async Task Worker_moves_message_to_dead_letter_after_database_retries_are_exhausted()
    {
        var fixture = await WorkerFixture.CreateAsync(
            maxInfrastructureRetries: 1,
            workerDatabaseUnavailable: true);
        try
        {
            var video = await fixture.CreateVideoAsync(includeVideoFile: true);
            var job = await fixture.CreateJobAsync(video.Id, ProcessingTaskType.Metadata);
            await fixture.PublishAsync(job);
            await fixture.WaitForQueueMessageCountAsync(
                fixture.DeadLetterQueue,
                1,
                TimeSpan.FromSeconds(20));
            await fixture.WaitForQueueToDrainAsync();

            Assert.Equal(ProcessingJobStatus.Pending, (await fixture.ReadJobAsync(job.Id)).Status);
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    [Fact]
    public async Task Worker_reconnects_and_processes_jobs_after_rabbitmq_closes_its_connection()
    {
        var fixture = await WorkerFixture.CreateAsync();
        try
        {
            await fixture.CloseWorkerConnectionAsync();
            var video = await fixture.CreateVideoAsync(includeVideoFile: true);
            var job = await fixture.CreateJobAsync(video.Id, ProcessingTaskType.Metadata);
            await fixture.PublishAsync(job);
            await fixture.WaitForStatusAsync(job.Id, ProcessingJobStatus.Completed, TimeSpan.FromSeconds(40));

            await using var dbContext = await fixture.DbContextFactory.CreateDbContextAsync();
            Assert.Single(await dbContext.JobResults.Where(result => result.JobId == job.Id).ToListAsync());
            await fixture.WaitForQueueToDrainAsync();
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    [Fact]
    public async Task Worker_shutdown_redelivers_unacknowledged_job_to_replacement_worker()
    {
        var fixture = await WorkerFixture.CreateAsync(blockFirstAttempt: true);
        try
        {
            var video = await fixture.CreateVideoAsync(includeVideoFile: true);
            var job = await fixture.CreateJobAsync(video.Id, ProcessingTaskType.Metadata);
            await fixture.PublishAsync(job);
            await fixture.WaitForBlockedAttemptAsync(TimeSpan.FromSeconds(15));
            await fixture.StopWorkerAsync();
            await fixture.WaitForStatusAsync(job.Id, ProcessingJobStatus.Retry, TimeSpan.FromSeconds(10));
            await fixture.StartReplacementWorkerAsync();
            await fixture.WaitForStatusAsync(job.Id, ProcessingJobStatus.Completed, TimeSpan.FromSeconds(30));

            var completed = await fixture.ReadJobAsync(job.Id);
            Assert.Equal(2, completed.AttemptCount);
            await using var dbContext = await fixture.DbContextFactory.CreateDbContextAsync();
            Assert.Single(await dbContext.JobResults.Where(result => result.JobId == job.Id).ToListAsync());
            await fixture.WaitForQueueToDrainAsync();
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    [Fact]
    public async Task Worker_renews_lease_while_processing_is_still_running()
    {
        var fixture = await WorkerFixture.CreateAsync(
            blockFirstAttempt: true,
            shortLeaseForHeartbeat: true);
        try
        {
            var video = await fixture.CreateVideoAsync(includeVideoFile: true);
            var job = await fixture.CreateJobAsync(video.Id, ProcessingTaskType.Metadata);
            await fixture.PublishAsync(job);
            await fixture.WaitForBlockedAttemptAsync(TimeSpan.FromSeconds(15));
            var initialLease = (await fixture.ReadJobAsync(job.Id)).LeaseExpiresAt!.Value;
            await fixture.WaitForLeaseRenewalAsync(
                job.Id,
                initialLease.AddSeconds(5),
                TimeSpan.FromSeconds(30));
            fixture.ReleaseBlockedAttempt();
            await fixture.WaitForStatusAsync(job.Id, ProcessingJobStatus.Completed, TimeSpan.FromSeconds(15));
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    private sealed class WorkerFixture : IAsyncDisposable
    {
        private readonly IConnection _connection;
        private readonly IChannel _publisherChannel;
        private readonly Func<IVideoProcessor?, IHost> _workerHostFactory;
        private readonly List<Guid> _videoIds = [];
        private readonly BlockingVideoProcessor? _blockingProcessor;
        private IHost _host;

        private WorkerFixture(
            string storageRoot,
            string exchange,
            string queue,
            string routingKey,
            string retryExchange,
            string retryQueue,
            string retryRoutingKey,
            string deadLetterExchange,
            string deadLetterQueue,
            string deadLetterRoutingKey,
            IConnection connection,
            IChannel publisherChannel,
            IHost host,
            Func<IVideoProcessor?, IHost> workerHostFactory,
            BlockingVideoProcessor? blockingProcessor,
            IDbContextFactory<MediaDbContext> dbContextFactory,
            IVideoFileStorage storage)
        {
            StorageRoot = storageRoot;
            Exchange = exchange;
            Queue = queue;
            RoutingKey = routingKey;
            RetryExchange = retryExchange;
            RetryQueue = retryQueue;
            RetryRoutingKey = retryRoutingKey;
            DeadLetterExchange = deadLetterExchange;
            DeadLetterQueue = deadLetterQueue;
            DeadLetterRoutingKey = deadLetterRoutingKey;
            _connection = connection;
            _publisherChannel = publisherChannel;
            _host = host;
            _workerHostFactory = workerHostFactory;
            _blockingProcessor = blockingProcessor;
            DbContextFactory = dbContextFactory;
            Storage = storage;
        }

        public string StorageRoot { get; }
        public string Exchange { get; }
        public string Queue { get; }
        public string RoutingKey { get; }
        public string RetryExchange { get; }
        public string RetryQueue { get; }
        public string RetryRoutingKey { get; }
        public string DeadLetterExchange { get; }
        public string DeadLetterQueue { get; }
        public string DeadLetterRoutingKey { get; }
        public IDbContextFactory<MediaDbContext> DbContextFactory { get; }
        public IVideoFileStorage Storage { get; }

        public static async Task<WorkerFixture> CreateAsync(
            int maxInfrastructureRetries = 5,
            bool workerDatabaseUnavailable = false,
            bool blockFirstAttempt = false,
            bool shortLeaseForHeartbeat = false)
        {
            var ffmpegPath = Environment.GetEnvironmentVariable("MediaWorker__FfmpegPath") ?? "ffmpeg";
            var ffprobePath = Environment.GetEnvironmentVariable("MediaWorker__FfprobePath") ?? "ffprobe";
            var databaseConnectionString = GetRequiredSetting("ConnectionStrings__PostgreSql");
            var workerConnectionString = workerDatabaseUnavailable
                ? "Host=127.0.0.1;Port=1;Database=unavailable;Username=invalid;Password=invalid;Timeout=1"
                : databaseConnectionString;
            var hostName = GetRequiredSetting("RabbitMq__HostName");
            var userName = GetRequiredSetting("RabbitMq__UserName");
            var password = GetRequiredSetting("RabbitMq__Password");
            var portValue = Environment.GetEnvironmentVariable("RabbitMq__Port");
            var port = int.Parse(string.IsNullOrWhiteSpace(portValue) ? "5672" : portValue);
            var virtualHost = Environment.GetEnvironmentVariable("RabbitMq__VirtualHost") ?? "/";
            var testId = Guid.NewGuid().ToString("N");
            var exchange = $"media.worker.test.{testId}";
            var queue = $"media.worker.test.{testId}";
            var routingKey = $"media.worker.test.{testId}.requested";
            var retryExchange = $"{exchange}.retry";
            var retryQueue = $"{queue}.retry";
            var retryRoutingKey = $"{routingKey}.retry";
            var deadLetterExchange = $"{exchange}.dead-letter";
            var deadLetterQueue = $"{queue}.dead-letter";
            var deadLetterRoutingKey = $"{routingKey}.dead-letter";
            var storageRoot = Path.Combine(Path.GetTempPath(), $"media-worker-test-{testId}");
            Directory.CreateDirectory(storageRoot);

            var connectionFactory = new ConnectionFactory
            {
                HostName = hostName,
                Port = port,
                UserName = userName,
                Password = password,
                VirtualHost = virtualHost,
                AutomaticRecoveryEnabled = true
            };
            var connection = await connectionFactory.CreateConnectionAsync();
            var publisherChannel = await connection.CreateChannelAsync(
                new CreateChannelOptions(
                    publisherConfirmationsEnabled: true,
                    publisherConfirmationTrackingEnabled: true));
            await publisherChannel.ExchangeDeclareAsync(exchange, ExchangeType.Direct, durable: true);
            await publisherChannel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false);
            await publisherChannel.QueueBindAsync(queue, exchange, routingKey);

            IHost BuildWorkerHost(IVideoProcessor? processorOverride) =>
                Host.CreateDefaultBuilder()
                    .ConfigureLogging(logging => logging.ClearProviders())
                    .ConfigureServices(services =>
                    {
                        services.AddDbContextFactory<MediaDbContext>(options =>
                            options.UseNpgsql(workerConnectionString));
                        services.Configure<WorkerOptions>(options =>
                        {
                            options.StorageRootPath = storageRoot;
                            options.FfmpegPath = ffmpegPath;
                            options.FfprobePath = ffprobePath;
                            options.PrefetchCount = 1;
                            options.ProcessingTimeoutSeconds = shortLeaseForHeartbeat ? 10 : 30;
                            options.LeaseDurationSeconds = shortLeaseForHeartbeat ? 54 : 120;
                            options.RetryBaseDelaySeconds = 1;
                            options.RetryMaxDelaySeconds = 2;
                            options.MaxInfrastructureRetries = maxInfrastructureRetries;
                        });
                        services.Configure<WorkerRabbitMqOptions>(options =>
                        {
                            options.HostName = hostName;
                            options.Port = port;
                            options.UserName = userName;
                            options.Password = password;
                            options.VirtualHost = virtualHost;
                            options.Exchange = exchange;
                            options.Queue = queue;
                            options.RoutingKey = routingKey;
                            options.RetryExchange = retryExchange;
                            options.RetryQueue = retryQueue;
                            options.RetryRoutingKey = retryRoutingKey;
                            options.DeadLetterExchange = deadLetterExchange;
                            options.DeadLetterQueue = deadLetterQueue;
                            options.DeadLetterRoutingKey = deadLetterRoutingKey;
                        });
                        services.AddSingleton<IVideoFileStorage, LocalVideoFileStorage>();
                        if (processorOverride is null)
                        {
                            services.AddSingleton<IVideoProcessor, ExternalVideoProcessor>();
                        }
                        else
                        {
                            services.AddSingleton(processorOverride);
                        }

                        services.AddHostedService<MediaWorker.Worker>();
                    })
                    .Build();

            var blockingProcessor = blockFirstAttempt ? new BlockingVideoProcessor() : null;
            var host = BuildWorkerHost(blockingProcessor);

            try
            {
                IDbContextFactory<MediaDbContext> dbContextFactory =
                    new PooledDbContextFactory<MediaDbContext>(
                        new DbContextOptionsBuilder<MediaDbContext>()
                            .UseNpgsql(databaseConnectionString)
                            .Options);
                await using (var dbContext = await dbContextFactory.CreateDbContextAsync())
                {
                    await dbContext.Database.MigrateAsync();
                }

                await host.StartAsync();
                await WaitForWorkerConsumerAsync(connection, queue, TimeSpan.FromSeconds(20));
                var storage = host.Services.GetRequiredService<IVideoFileStorage>();
                return new WorkerFixture(
                    storageRoot,
                    exchange,
                    queue,
                    routingKey,
                    retryExchange,
                    retryQueue,
                    retryRoutingKey,
                    deadLetterExchange,
                    deadLetterQueue,
                    deadLetterRoutingKey,
                    connection,
                    publisherChannel,
                    host,
                    BuildWorkerHost,
                    blockingProcessor,
                    dbContextFactory,
                    storage);
            }
            catch
            {
                host.Dispose();
                await publisherChannel.DisposeAsync();
                await connection.DisposeAsync();
                Directory.Delete(storageRoot, recursive: true);
                throw;
            }
        }

        public async Task<Video> CreateVideoAsync(bool includeVideoFile, bool invalidMedia = false)
        {
            var videoId = Guid.NewGuid();
            var relativePath = Path.Combine("originals", $"{videoId:N}.mp4");
            var sourcePath = Storage.ResolveSourcePath(relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
            if (includeVideoFile)
            {
                if (invalidMedia)
                {
                    await File.WriteAllTextAsync(sourcePath, "not a valid video stream");
                }
                else
                {
                    await CreateSampleVideoAsync(sourcePath);
                }
            }

            var video = new Video
            {
                Id = videoId,
                OriginalFileName = "worker-test.mp4",
                StoredFileName = Path.GetFileName(sourcePath),
                OriginalFilePath = relativePath,
                ContentType = "video/mp4",
                FileExtension = ".mp4",
                FileSize = includeVideoFile ? new FileInfo(sourcePath).Length : 1024,
                CreatedAt = DateTimeOffset.UtcNow
            };
            await using var dbContext = await DbContextFactory.CreateDbContextAsync();
            dbContext.Videos.Add(video);
            await dbContext.SaveChangesAsync();
            _videoIds.Add(video.Id);
            return video;
        }

        public async Task<ProcessingJob> CreateJobAsync(
            Guid videoId,
            ProcessingTaskType taskType,
            int maxAttempts = 3,
            ProcessingJobStatus status = ProcessingJobStatus.Pending,
            int attemptCount = 0,
            DateTimeOffset? leaseExpiresAt = null)
        {
            var job = new ProcessingJob
            {
                Id = Guid.NewGuid(),
                VideoId = videoId,
                TaskType = taskType,
                Status = status,
                Progress = 0,
                AttemptCount = attemptCount,
                MaxAttempts = maxAttempts,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
                LeaseExpiresAt = leaseExpiresAt
            };
            await using var dbContext = await DbContextFactory.CreateDbContextAsync();
            dbContext.Jobs.Add(job);
            await dbContext.SaveChangesAsync();
            return job;
        }

        public async Task CreateSourceVideoAsync(Guid videoId)
        {
            await using var dbContext = await DbContextFactory.CreateDbContextAsync();
            var video = await dbContext.Videos.SingleAsync(item => item.Id == videoId);
            var sourcePath = Storage.ResolveSourcePath(video.OriginalFilePath);
            Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
            await CreateSampleVideoAsync(sourcePath);
            video.FileSize = new FileInfo(sourcePath).Length;
            await dbContext.SaveChangesAsync();
        }

        public async Task PublishAsync(ProcessingJob job)
        {
            var message = new VideoProcessingRequestedMessage(
                Guid.NewGuid(),
                job.Id,
                job.VideoId,
                job.TaskType.ToString(),
                DateTimeOffset.UtcNow,
                Guid.NewGuid().ToString("N"));
            var properties = new BasicProperties
            {
                Persistent = true,
                MessageId = message.MessageId.ToString(),
                CorrelationId = message.CorrelationId,
                ContentType = "application/json",
                Type = "VideoProcessingRequested"
            };
            var body = JsonSerializer.SerializeToUtf8Bytes(message);
            await _publisherChannel.BasicPublishAsync(
                Exchange,
                RoutingKey,
                mandatory: true,
                properties,
                body);
        }

        public async Task PublishRawAsync(string body)
        {
            var properties = new BasicProperties
            {
                Persistent = true,
                MessageId = Guid.NewGuid().ToString(),
                CorrelationId = Guid.NewGuid().ToString("N"),
                ContentType = "application/json"
            };
            await _publisherChannel.BasicPublishAsync(
                Exchange,
                RoutingKey,
                mandatory: true,
                properties,
                System.Text.Encoding.UTF8.GetBytes(body));
        }

        public async Task CloseWorkerConnectionAsync()
        {
            var hostName = GetRequiredSetting("RabbitMq__HostName");
            var userName = GetRequiredSetting("RabbitMq__UserName");
            var password = GetRequiredSetting("RabbitMq__Password");
            var managementPortValue = Environment.GetEnvironmentVariable("RabbitMq__ManagementPort");
            var managementPort = int.Parse(
                string.IsNullOrWhiteSpace(managementPortValue) ? "15672" : managementPortValue);
            using var handler = new HttpClientHandler
            {
                Credentials = new NetworkCredential(userName, password)
            };
            using var client = new HttpClient(handler)
            {
                BaseAddress = new Uri($"http://{hostName}:{managementPort}/api/")
            };
            string? connectionName = null;
            var activeNames = new List<string>();
            using var timeoutSource = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (!timeoutSource.IsCancellationRequested && connectionName is null)
            {
                using var response = await client.GetAsync("connections", timeoutSource.Token);
                response.EnsureSuccessStatusCode();
                using var connections = JsonDocument.Parse(await response.Content.ReadAsStringAsync(
                    timeoutSource.Token));
                var connection = connections.RootElement
                    .EnumerateArray()
                    .FirstOrDefault(item =>
                        item.TryGetProperty("client_properties", out var properties)
                        && properties.TryGetProperty("connection_name", out var name)
                        && name.GetString() == $"MediaWorker-{Queue}");
                if (connection.ValueKind != JsonValueKind.Undefined)
                {
                    connectionName = connection.GetProperty("name").GetString();
                    break;
                }

                activeNames = connections.RootElement
                    .EnumerateArray()
                    .Select(item =>
                        item.TryGetProperty("client_properties", out var properties)
                        && properties.TryGetProperty("connection_name", out var name)
                            ? name.GetString() ?? "(unnamed)"
                            : "(unnamed)")
                    .ToList();
                await Task.Delay(TimeSpan.FromMilliseconds(250), timeoutSource.Token);
            }

            Assert.False(
                string.IsNullOrWhiteSpace(connectionName),
                $"RabbitMQ did not report the Worker connection; active client names: {string.Join(", ", activeNames)}.");
            using var closed = await client.DeleteAsync(
                $"connections/{Uri.EscapeDataString(connectionName!)}");
            Assert.True(closed.IsSuccessStatusCode);
        }

        private static async Task WaitForWorkerConsumerAsync(
            IConnection connection,
            string queue,
            TimeSpan timeout)
        {
            using var timeoutSource = new CancellationTokenSource(timeout);
            while (!timeoutSource.IsCancellationRequested)
            {
                try
                {
                    await using var channel = await connection.CreateChannelAsync(
                        cancellationToken: timeoutSource.Token);
                    var state = await channel.QueueDeclarePassiveAsync(queue, timeoutSource.Token);
                    if (state.ConsumerCount > 0)
                    {
                        return;
                    }
                }
                catch (RabbitMQ.Client.Exceptions.OperationInterruptedException exception)
                    when (exception.ShutdownReason?.ReplyCode == 404)
                {
                }

                await Task.Delay(TimeSpan.FromMilliseconds(100), timeoutSource.Token);
            }

            throw new TimeoutException($"Worker did not consume queue '{queue}' within {timeout}.");
        }

        public async Task<ProcessingJob> ReadJobAsync(Guid jobId)
        {
            await using var dbContext = await DbContextFactory.CreateDbContextAsync();
            return await dbContext.Jobs.AsNoTracking().SingleAsync(job => job.Id == jobId);
        }

        public async Task WaitForStatusAsync(
            Guid jobId,
            ProcessingJobStatus status,
            TimeSpan timeout)
        {
            using var timeoutSource = new CancellationTokenSource(timeout);
            while (!timeoutSource.IsCancellationRequested)
            {
                var job = await ReadJobAsync(jobId);
                if (job.Status == status)
                {
                    return;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(100), timeoutSource.Token);
            }

            throw new TimeoutException($"Job '{jobId}' did not reach status '{status}' within {timeout}.");
        }

        public async Task WaitForQueueToDrainAsync()
        {
            using var channel = await _connection.CreateChannelAsync();
            using var timeoutSource = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!timeoutSource.IsCancellationRequested)
            {
                var state = await channel.QueueDeclarePassiveAsync(Queue, timeoutSource.Token);
                if (state.MessageCount == 0 && state.ConsumerCount == 1)
                {
                    return;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(100), timeoutSource.Token);
            }

            throw new TimeoutException($"Worker queue '{Queue}' did not drain.");
        }

        public async Task WaitForQueueMessageCountAsync(
            string queue,
            uint expectedCount,
            TimeSpan timeout)
        {
            using var timeoutSource = new CancellationTokenSource(timeout);
            while (!timeoutSource.IsCancellationRequested)
            {
                await using var channel = await _connection.CreateChannelAsync(
                    cancellationToken: timeoutSource.Token);
                try
                {
                    var state = await channel.QueueDeclarePassiveAsync(queue, timeoutSource.Token);
                    if (state.MessageCount >= expectedCount)
                    {
                        return;
                    }
                }
                catch (RabbitMQ.Client.Exceptions.OperationInterruptedException exception)
                    when (exception.ShutdownReason?.ReplyCode == 404)
                {
                }

                await Task.Delay(TimeSpan.FromMilliseconds(100), timeoutSource.Token);
            }

            throw new TimeoutException(
                $"Queue '{queue}' did not contain at least {expectedCount} message(s).");
        }

        public async Task WaitForBlockedAttemptAsync(TimeSpan timeout)
        {
            if (_blockingProcessor is null)
            {
                throw new InvalidOperationException("This Worker fixture has no blocking processor.");
            }

            await _blockingProcessor.Started.Task.WaitAsync(timeout);
        }

        public void ReleaseBlockedAttempt()
        {
            if (_blockingProcessor is null)
            {
                throw new InvalidOperationException("This Worker fixture has no blocking processor.");
            }

            _blockingProcessor.Release();
        }

        public async Task WaitForLeaseRenewalAsync(
            Guid jobId,
            DateTimeOffset minimumLeaseExpiry,
            TimeSpan timeout)
        {
            using var timeoutSource = new CancellationTokenSource(timeout);
            while (!timeoutSource.IsCancellationRequested)
            {
                if ((await ReadJobAsync(jobId)).LeaseExpiresAt > minimumLeaseExpiry)
                {
                    return;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(100), timeoutSource.Token);
            }

            throw new TimeoutException($"Job '{jobId}' lease was not renewed within {timeout}.");
        }

        public async Task StopWorkerAsync()
        {
            await _host.StopAsync(TimeSpan.FromSeconds(10));
        }

        public async Task StartReplacementWorkerAsync()
        {
            _host.Dispose();
            _host = _workerHostFactory(null);
            await _host.StartAsync();
            await WaitForWorkerConsumerAsync(_connection, Queue, TimeSpan.FromSeconds(20));
        }

        public async ValueTask DisposeAsync()
        {
            await _host.StopAsync(TimeSpan.FromSeconds(5));
            await using (var dbContext = await DbContextFactory.CreateDbContextAsync())
            {
                await dbContext.Videos
                    .Where(video => _videoIds.Contains(video.Id))
                    .ExecuteDeleteAsync();
            }

            await _publisherChannel.QueueDeleteAsync(Queue);
            await _publisherChannel.QueueDeleteAsync(RetryQueue);
            await _publisherChannel.QueueDeleteAsync(DeadLetterQueue);
            await _publisherChannel.ExchangeDeleteAsync(Exchange);
            await _publisherChannel.ExchangeDeleteAsync(RetryExchange);
            await _publisherChannel.ExchangeDeleteAsync(DeadLetterExchange);
            await _publisherChannel.DisposeAsync();
            await _connection.DisposeAsync();
            _host.Dispose();

            if (Directory.Exists(StorageRoot))
            {
                Directory.Delete(StorageRoot, recursive: true);
            }
        }

        private async Task CreateSampleVideoAsync(string outputPath)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = Environment.GetEnvironmentVariable("MediaWorker__FfmpegPath") ?? "ffmpeg",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };
            foreach (var argument in new[]
            {
                "-hide_banner", "-loglevel", "error",
                "-f", "lavfi", "-i", "testsrc=size=320x240:rate=25",
                "-f", "lavfi", "-i", "sine=frequency=1000:sample_rate=44100",
                "-t", "2", "-c:v", "mpeg4", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-shortest", "-y", outputPath
            })
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Could not start FFmpeg to generate a test video.");
            var stderrTask = process.StandardError.ReadToEndAsync();
            using var timeoutSource = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(timeoutSource.Token);
            var stderr = await stderrTask;
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"FFmpeg could not generate the real test video: {stderr}");
            }
        }

        private static string GetRequiredSetting(string name) =>
            Environment.GetEnvironmentVariable(name)
            ?? throw new InvalidOperationException($"Set {name} to run Media Worker integration tests.");
    }

    private sealed class BlockingVideoProcessor : IVideoProcessor
    {
        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task VerifyToolsAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public void Release() => _release.TrySetResult();

        public async Task<VideoProcessingResult> ProcessAsync(
            ProcessingTaskType taskType,
            Guid jobId,
            string sourcePath,
            long sourceFileSize,
            Func<int, CancellationToken, Task> reportProgressAsync,
            CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
            var metadata = new VideoMetadata(2, 320, 240, "25/1", "mp4", "mpeg4", null, sourceFileSize);
            return new VideoProcessingResult(
                "Metadata",
                null,
                JsonSerializer.Serialize(metadata),
                metadata,
                null);
        }
    }
}
