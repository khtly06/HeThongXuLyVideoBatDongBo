namespace MediaWorker.Configuration;

public sealed class WorkerOptions
{
    public const string SectionName = "MediaWorker";

    public string StorageRootPath { get; set; } = "../../storage";
    public string FfmpegPath { get; set; } = "ffmpeg";
    public string FfprobePath { get; set; } = "ffprobe";
    public int PrefetchCount { get; set; } = 1;
    public int ProcessingTimeoutSeconds { get; set; } = 600;
    public int LeaseDurationSeconds { get; set; } = 900;
    public int RetryBaseDelaySeconds { get; set; } = 2;
    public int RetryMaxDelaySeconds { get; set; } = 60;
    public int MaxInfrastructureRetries { get; set; } = 5;
}

public sealed class WorkerRabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    public string HostName { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string UserName { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string VirtualHost { get; set; } = "/";
    public string Exchange { get; set; } = "video.processing";
    public string Queue { get; set; } = "video.processing";
    public string RoutingKey { get; set; } = "video.processing.requested";
    public string RetryExchange { get; set; } = "video.processing.retry";
    public string RetryQueue { get; set; } = "video.processing.retry";
    public string RetryRoutingKey { get; set; } = "video.processing.retry";
    public string DeadLetterExchange { get; set; } = "video.processing.dead-letter";
    public string DeadLetterQueue { get; set; } = "video.processing.dead-letter";
    public string DeadLetterRoutingKey { get; set; } = "video.processing.dead-letter";
}
