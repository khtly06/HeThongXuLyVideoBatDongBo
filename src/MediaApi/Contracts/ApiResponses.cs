using AsyncVideoProcessing.Shared.Entities;

namespace MediaApi.Contracts;

public sealed record CreateJobRequest(string TaskType);

public sealed record JobResultResponse(
    Guid Id,
    string ResultType,
    string? OutputFilePath,
    string? ResultData,
    DateTimeOffset CreatedAt);

public sealed record JobResponse(
    Guid Id,
    Guid VideoId,
    string TaskType,
    string Status,
    int Progress,
    int AttemptCount,
    int MaxAttempts,
    string? ErrorMessage,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<JobResultResponse> Results);

public sealed record VideoResponse(
    Guid Id,
    string OriginalFileName,
    string StoredFileName,
    string OriginalFilePath,
    string ContentType,
    string FileExtension,
    long FileSize,
    double? Duration,
    int? Width,
    int? Height,
    DateTimeOffset CreatedAt,
    IReadOnlyList<JobResponse> Jobs);

public sealed record VideoListItemResponse(
    Guid Id,
    string OriginalFileName,
    string ContentType,
    string FileExtension,
    long FileSize,
    DateTimeOffset CreatedAt,
    int JobCount,
    ProcessingJobStatus? LatestJobStatus);

public sealed record PagedResponse<T>(
    IReadOnlyList<T> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages);
