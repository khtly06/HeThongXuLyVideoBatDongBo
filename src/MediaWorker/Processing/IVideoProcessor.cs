using AsyncVideoProcessing.Shared.Entities;

namespace MediaWorker.Processing;

public interface IVideoProcessor
{
    Task VerifyToolsAsync(CancellationToken cancellationToken);

    Task<VideoProcessingResult> ProcessAsync(
        ProcessingTaskType taskType,
        Guid jobId,
        string sourcePath,
        long sourceFileSize,
        Func<int, CancellationToken, Task> reportProgressAsync,
        CancellationToken cancellationToken);
}
