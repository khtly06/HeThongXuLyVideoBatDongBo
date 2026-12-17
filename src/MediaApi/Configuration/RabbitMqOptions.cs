namespace MediaApi.Configuration;

public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    public bool OutboxPublisherEnabled { get; set; } = true;
    public string HostName { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string UserName { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string VirtualHost { get; set; } = "/";
    public string Exchange { get; set; } = "video.processing";
    public string Queue { get; set; } = "video.processing";
    public string RoutingKey { get; set; } = "video.processing.requested";
    public int PollIntervalMilliseconds { get; set; } = 1000;
    public int BatchSize { get; set; } = 10;
    public int RetryBaseDelaySeconds { get; set; } = 2;
    public int RetryMaxDelaySeconds { get; set; } = 60;
}
