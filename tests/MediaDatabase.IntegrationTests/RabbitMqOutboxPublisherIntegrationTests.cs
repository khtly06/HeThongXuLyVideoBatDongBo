using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AsyncVideoProcessing.Shared.Data;
using AsyncVideoProcessing.Shared.Entities;
using AsyncVideoProcessing.Shared.Messaging;
using MediaApi.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;

namespace MediaDatabase.IntegrationTests;

public sealed class RabbitMqOutboxPublisherIntegrationTests
{
    [Fact]
    public async Task Api_job_is_persisted_and_published_to_durable_rabbitmq_queue()
    {
        var hostName = GetRequiredSetting("RabbitMq__HostName");
        var userName = GetRequiredSetting("RabbitMq__UserName");
        var password = GetRequiredSetting("RabbitMq__Password");
        var portValue = Environment.GetEnvironmentVariable("RabbitMq__Port");
        var port = int.Parse(string.IsNullOrWhiteSpace(portValue) ? "5672" : portValue);
        var testId = Guid.NewGuid().ToString("N");
        var exchangeName = $"video.processing.test.{testId}";
        var queueName = $"video.processing.test.{testId}";
        var routingKey = $"video.processing.test.{testId}.requested";

        var connectionFactory = new ConnectionFactory
        {
            HostName = hostName,
            Port = port,
            UserName = userName,
            Password = password,
            VirtualHost = Environment.GetEnvironmentVariable("RabbitMq__VirtualHost") ?? "/"
        };
        await using var connection = await connectionFactory.CreateConnectionAsync();

        using var factory = new PublisherEnabledApiApplicationFactory(exchangeName, queueName, routingKey);
        using var client = factory.CreateClient();
        await factory.EnsureDatabaseAsync();
        await using var channel = await connection.CreateChannelAsync();
        var videoId = await CreateVideoAsync(factory);
        Guid? jobId = null;
        try
        {
            using var response = await client.PostAsJsonAsync(
                $"/videos/{videoId}/jobs",
                new CreateJobRequest("Thumbnail"));
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var job = await response.Content.ReadFromJsonAsync<JobResponse>();
            Assert.NotNull(job);
            jobId = job.Id;

            await using var scope = factory.Services.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
            var outboxMessage = (await dbContext.OutboxMessages.ToListAsync())
                .Single(message => message.Payload.Contains(job.Id.ToString()));

            await WaitForPublishedAsync(dbContext, outboxMessage, TimeSpan.FromSeconds(30));
            await channel.ExchangeDeclarePassiveAsync(exchangeName);
            await channel.QueueDeclarePassiveAsync(queueName);
            var (published, publishedMessage) = await WaitForMessageAsync(
                channel,
                queueName,
                job.Id,
                TimeSpan.FromSeconds(30));
            Assert.Equal(outboxMessage.Id.ToString(), published.BasicProperties.MessageId);
            Assert.True(published.BasicProperties.Persistent);
            Assert.Equal(routingKey, published.RoutingKey);
            Assert.Equal(published.BasicProperties.CorrelationId, publishedMessage.CorrelationId);
            Assert.NotEmpty(publishedMessage.CorrelationId);
            Assert.NotEqual(default, publishedMessage.CreatedAt);
            Assert.Equal(job.Id, publishedMessage.JobId);
            Assert.Equal(videoId, publishedMessage.VideoId);
            Assert.Equal("Thumbnail", publishedMessage.TaskType);

            Assert.Equal(OutboxStatus.Published, outboxMessage.Status);
            Assert.NotNull(outboxMessage.PublishedAt);
            Assert.Equal(0, outboxMessage.RetryCount);
        }
        finally
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
            if (jobId.HasValue)
            {
                var outboxMessages = await dbContext.OutboxMessages.ToListAsync();
                dbContext.OutboxMessages.RemoveRange(
                    outboxMessages.Where(message => message.Payload.Contains(jobId.Value.ToString())));
                await dbContext.SaveChangesAsync();
            }

            await dbContext.Videos
                .Where(video => video.Id == videoId)
                .ExecuteDeleteAsync();
            await channel.QueueDeleteAsync(queueName);
            await channel.ExchangeDeleteAsync(exchangeName);
        }
    }

    private static async Task<Guid> CreateVideoAsync(ApiApplicationFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
        var video = new Video
        {
            Id = Guid.NewGuid(),
            OriginalFileName = "rabbitmq-test.mp4",
            StoredFileName = $"{Guid.NewGuid():N}.mp4",
            OriginalFilePath = "originals/rabbitmq-test.mp4",
            ContentType = "video/mp4",
            FileExtension = ".mp4",
            FileSize = 1024,
            CreatedAt = DateTimeOffset.UtcNow
        };
        dbContext.Videos.Add(video);
        await dbContext.SaveChangesAsync();
        return video.Id;
    }

    private static async Task<(BasicGetResult Delivery, VideoProcessingRequestedMessage Message)> WaitForMessageAsync(
        IChannel channel,
        string queueName,
        Guid targetJobId,
        TimeSpan timeout)
    {
        using var cancellationSource = new CancellationTokenSource(timeout);
        while (!cancellationSource.IsCancellationRequested)
        {
            var result = await channel.BasicGetAsync(queueName, autoAck: false, cancellationSource.Token);
            if (result is not null)
            {
                var message = JsonSerializer.Deserialize<VideoProcessingRequestedMessage>(result.Body.Span);
                if (message?.JobId == targetJobId)
                {
                    await channel.BasicAckAsync(result.DeliveryTag, multiple: false);
                    return (result, message);
                }

                await channel.BasicNackAsync(result.DeliveryTag, multiple: false, requeue: true);
                throw new InvalidDataException(
                    $"Unexpected message was received from isolated test queue '{queueName}'.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationSource.Token);
        }

        throw new TimeoutException($"No message was published to queue '{queueName}' within {timeout}.");
    }

    private static async Task WaitForPublishedAsync(
        MediaDbContext dbContext,
        OutboxMessage outboxMessage,
        TimeSpan timeout)
    {
        using var cancellationSource = new CancellationTokenSource(timeout);
        while (!cancellationSource.IsCancellationRequested)
        {
            await dbContext.Entry(outboxMessage).ReloadAsync(cancellationSource.Token);
            if (outboxMessage.Status == OutboxStatus.Published)
                return;
            if (outboxMessage.Status == OutboxStatus.Failed)
            {
                throw new InvalidOperationException(
                    $"Outbox message '{outboxMessage.Id}' was marked Failed before publish.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationSource.Token);
        }

        throw new TimeoutException(
            $"Outbox message '{outboxMessage.Id}' was not published within {timeout}.");
    }

    private static string GetRequiredSetting(string name) =>
        Environment.GetEnvironmentVariable(name)
        ?? throw new InvalidOperationException($"Set {name} to run RabbitMQ integration tests.");

    private sealed class PublisherEnabledApiApplicationFactory : ApiApplicationFactory
    {
        public PublisherEnabledApiApplicationFactory(
            string exchangeName,
            string queueName,
            string routingKey) : base(
                enableOutboxPublisher: true,
                configurationOverrides: new Dictionary<string, string?>
                {
                    ["RabbitMq:HostName"] = GetRequiredSetting("RabbitMq__HostName"),
                    ["RabbitMq:Port"] = Environment.GetEnvironmentVariable("RabbitMq__Port") ?? "5672",
                    ["RabbitMq:UserName"] = GetRequiredSetting("RabbitMq__UserName"),
                    ["RabbitMq:Password"] = GetRequiredSetting("RabbitMq__Password"),
                    ["RabbitMq:VirtualHost"] = Environment.GetEnvironmentVariable("RabbitMq__VirtualHost") ?? "/",
                    ["RabbitMq:Exchange"] = exchangeName,
                    ["RabbitMq:Queue"] = queueName,
                    ["RabbitMq:RoutingKey"] = routingKey
                })
        {
        }
    }
}
