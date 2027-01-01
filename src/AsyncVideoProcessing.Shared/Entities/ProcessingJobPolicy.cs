namespace AsyncVideoProcessing.Shared.Entities;

public static class ProcessingJobPolicy
{
    public static bool CanRetry(ProcessingJob job) => job.AttemptCount < job.MaxAttempts;

    public static bool ShouldAcknowledgeDuplicate(ProcessingJobStatus status) =>
        status is ProcessingJobStatus.Completed or ProcessingJobStatus.Cancelled;
}
