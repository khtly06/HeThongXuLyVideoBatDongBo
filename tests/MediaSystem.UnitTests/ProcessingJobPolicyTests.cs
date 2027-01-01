using AsyncVideoProcessing.Shared.Entities;

namespace MediaSystem.UnitTests;

public sealed class ProcessingJobPolicyTests
{
    [Theory]
    [InlineData(0, 3, true)]
    [InlineData(2, 3, true)]
    [InlineData(3, 3, false)]
    [InlineData(4, 3, false)]
    public void CanRetry_respects_maximum_attempt_count(int attempts, int maximum, bool expected)
    {
        var job = new ProcessingJob { AttemptCount = attempts, MaxAttempts = maximum };

        Assert.Equal(expected, ProcessingJobPolicy.CanRetry(job));
    }

    [Theory]
    [InlineData(ProcessingJobStatus.Completed, true)]
    [InlineData(ProcessingJobStatus.Cancelled, true)]
    [InlineData(ProcessingJobStatus.Pending, false)]
    [InlineData(ProcessingJobStatus.Processing, false)]
    [InlineData(ProcessingJobStatus.Retry, false)]
    [InlineData(ProcessingJobStatus.Failed, false)]
    public void ShouldAcknowledgeDuplicate_only_acknowledges_terminal_success_or_cancellation(
        ProcessingJobStatus status,
        bool expected)
    {
        Assert.Equal(expected, ProcessingJobPolicy.ShouldAcknowledgeDuplicate(status));
    }
}
