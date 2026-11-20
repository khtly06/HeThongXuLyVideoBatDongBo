namespace AsyncVideoProcessing.Shared.Entities;

public sealed class ProcessingJob
{
    public Guid Id { get; set; }
    public Guid VideoId { get; set; }
    public ProcessingTaskType TaskType { get; set; }
    public ProcessingJobStatus Status { get; set; }
    public int Progress { get; set; }
    public int AttemptCount { get; set; }
    public int MaxAttempts { get; set; } = 3;
    public string? ErrorMessage { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }

    public Video Video { get; set; } = null!;
    public ICollection<JobResult> Results { get; set; } = [];
}
