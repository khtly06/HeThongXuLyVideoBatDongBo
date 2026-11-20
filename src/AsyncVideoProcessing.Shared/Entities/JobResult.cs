namespace AsyncVideoProcessing.Shared.Entities;

public sealed class JobResult
{
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public string ResultType { get; set; } = string.Empty;
    public string? OutputFilePath { get; set; }
    public string? ResultData { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public ProcessingJob Job { get; set; } = null!;
}
