using AsyncVideoProcessing.Shared.Entities;

namespace MediaApi.Contracts;

public static class ApiResponseMapping
{
    public static VideoResponse ToResponse(Video video) =>
        new(
            video.Id,
            video.OriginalFileName,
            video.StoredFileName,
            video.OriginalFilePath,
            video.ContentType,
            video.FileExtension,
            video.FileSize,
            video.Duration,
            video.Width,
            video.Height,
            video.CreatedAt,
            video.Jobs.Select(ToResponse).ToArray());

    public static JobResponse ToResponse(ProcessingJob job) =>
        new(
            job.Id,
            job.VideoId,
            job.TaskType.ToString(),
            job.Status.ToString(),
            job.Progress,
            job.AttemptCount,
            job.MaxAttempts,
            job.ErrorMessage,
            job.CreatedAt,
            job.StartedAt,
            job.CompletedAt,
            job.UpdatedAt,
            job.Results.Select(result => new JobResultResponse(
                result.Id,
                result.ResultType,
                result.OutputFilePath,
                result.ResultData,
                result.CreatedAt)).ToArray());
}
