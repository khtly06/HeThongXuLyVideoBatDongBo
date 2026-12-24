using System.Diagnostics;
using System.Text.Json;
using AsyncVideoProcessing.Shared.Data;
using AsyncVideoProcessing.Shared.Entities;
using AsyncVideoProcessing.Shared.Messaging;
using MediaWorker.Configuration;
using MediaWorker.Processing;
using MediaWorker.Storage;
using Microsoft.EntityFrameworkCore;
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
            await fixture.WaitForQueueToDrainAsync();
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
        private readonly IHost _host;
        private readonly List<Guid> _videoIds = [];

        private WorkerFixture(
            string storageRoot,
            string exchange,
            string queue,
            string routingKey,
            IConnection connection,
            IChannel publisherChannel,
            IHost host,
            IDbContextFactory<MediaDbContext> dbContextFactory,
            IVideoFileStorage storage)
        {
            StorageRoot = storageRoot;
            Exchange = exchange;
            Queue = queue;
            RoutingKey = routingKey;
            _connection = connection;
            _publisherChannel = publisherChannel;
            _host = host;
            DbContextFactory = dbContextFactory;
            Storage = storage;
        }

        public string StorageRoot { get; }
        public string Exchange { get; }
        public string Queue { get; }
        public string RoutingKey { get; }
        public IDbContextFactory<MediaDbContext> DbContextFactory { get; }
        public IVideoFileStorage Storage { get; }

        public static async Task<WorkerFixture> CreateAsync()
        {
            var ffmpegPath = Environment.GetEnvironmentVariable("MediaWorker__FfmpegPath") ?? "ffmpeg";
            var ffprobePath = Environment.GetEnvironmentVariable("MediaWorker__FfprobePath") ?? "ffprobe";
            var databaseConnectionString = GetRequiredSetting("ConnectionStrings__PostgreSql");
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

            var host = Host.CreateDefaultBuilder()
                .ConfigureLogging(logging => logging.ClearProviders())
                .ConfigureServices(services =>
                {
                    services.AddDbContextFactory<MediaDbContext>(options =>
                        options.UseNpgsql(databaseConnectionString));
                    services.Configure<WorkerOptions>(options =>
                    {
                        options.StorageRootPath = storageRoot;
                        options.FfmpegPath = ffmpegPath;
                        options.FfprobePath = ffprobePath;
                        options.PrefetchCount = 1;
                        options.ProcessingTimeoutSeconds = 30;
                        options.LeaseDurationSeconds = 120;
                        options.RetryBaseDelaySeconds = 1;
                        options.RetryMaxDelaySeconds = 2;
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
                    });
                    services.AddSingleton<IVideoFileStorage, LocalVideoFileStorage>();
                    services.AddSingleton<IVideoProcessor, ExternalVideoProcessor>();
                    services.AddHostedService<MediaWorker.Worker>();
                })
                .Build();

            try
            {
                var dbContextFactory = host.Services.GetRequiredService<IDbContextFactory<MediaDbContext>>();
                await using (var dbContext = await dbContextFactory.CreateDbContextAsync())
                {
                    await dbContext.Database.MigrateAsync();
                }

                await host.StartAsync();
                var storage = host.Services.GetRequiredService<IVideoFileStorage>();
                return new WorkerFixture(
                    storageRoot,
                    exchange,
                    queue,
                    routingKey,
                    connection,
                    publisherChannel,
                    host,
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
            int maxAttempts = 3)
        {
            var job = new ProcessingJob
            {
                Id = Guid.NewGuid(),
                VideoId = videoId,
                TaskType = taskType,
                Status = ProcessingJobStatus.Pending,
                Progress = 0,
                AttemptCount = 0,
                MaxAttempts = maxAttempts,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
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
            await _publisherChannel.ExchangeDeleteAsync(Exchange);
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
}
