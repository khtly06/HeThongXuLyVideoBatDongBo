namespace AsyncVideoProcessing.Shared.Entities;

public enum ProcessingJobStatus
{
    Pending,
    Processing,
    Completed,
    Failed,
    Retry,
    Cancelled
}
