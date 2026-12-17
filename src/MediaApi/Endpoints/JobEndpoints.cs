using System.Text.Json;
using System.Diagnostics;
using AsyncVideoProcessing.Shared.Data;
using AsyncVideoProcessing.Shared.Entities;
using AsyncVideoProcessing.Shared.Messaging;
using MediaApi.Contracts;
using Microsoft.EntityFrameworkCore;

namespace MediaApi.Endpoints;

public static class JobEndpoints
{
    public static IEndpointRouteBuilder MapJobEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/videos/{id:guid}/jobs", CreateAsync)
            .WithTags("Jobs")
            .Produces<JobResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        endpoints.MapGet("/jobs/{id:guid}", GetByIdAsync)
            .WithTags("Jobs")
            .Produces<JobResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }

    private static async Task<IResult> CreateAsync(
        Guid id,
        CreateJobRequest request,
        HttpContext httpContext,
        MediaDbContext dbContext,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.TaskType)
            || !TryParseTaskType(request.TaskType, out var taskType))
        {
            return ApiErrors.Problem(
                StatusCodes.Status400BadRequest,
                "invalid_task_type",
                "Invalid task type",
                "TaskType must be Thumbnail or Metadata.");
        }

        if (taskType is not ProcessingTaskType.Thumbnail and not ProcessingTaskType.Metadata)
        {
            return ApiErrors.Problem(
                StatusCodes.Status400BadRequest,
                "unsupported_task_type",
                "Unsupported task type",
                "Only Thumbnail and Metadata jobs are currently supported.");
        }

        if (!await dbContext.Videos.AnyAsync(video => video.Id == id, cancellationToken))
        {
            return ApiErrors.Problem(
                StatusCodes.Status404NotFound,
                "video_not_found",
                "Video not found",
                $"No video exists with ID '{id}'.");
        }

        var now = DateTimeOffset.UtcNow;
        var job = new ProcessingJob
        {
            Id = Guid.NewGuid(),
            VideoId = id,
            TaskType = taskType,
            Status = ProcessingJobStatus.Pending,
            Progress = 0,
            AttemptCount = 0,
            MaxAttempts = 3,
            CreatedAt = now,
            UpdatedAt = now
        };
        var outboxMessageId = Guid.NewGuid();
        var correlationId = Activity.Current?.TraceId.ToString() ?? httpContext.TraceIdentifier;
        var outboxMessage = new OutboxMessage
        {
            Id = outboxMessageId,
            EventType = "VideoProcessingRequested",
            Payload = JsonSerializer.Serialize(new VideoProcessingRequestedMessage(
                outboxMessageId,
                job.Id,
                job.VideoId,
                job.TaskType.ToString(),
                now,
                correlationId)),
            CreatedAt = now,
            Status = OutboxStatus.Pending,
            RetryCount = 0
        };

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        dbContext.Jobs.Add(job);
        dbContext.OutboxMessages.Add(outboxMessage);
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation(
            "Created {TaskType} job {JobId} for video {VideoId}",
            job.TaskType,
            job.Id,
            job.VideoId);

        return Results.Accepted($"/jobs/{job.Id}", ApiResponseMapping.ToResponse(job));
    }

    private static async Task<IResult> GetByIdAsync(
        Guid id,
        MediaDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var job = await dbContext.Jobs
            .AsNoTracking()
            .Include(item => item.Results)
            .SingleOrDefaultAsync(item => item.Id == id, cancellationToken);

        return job is null
            ? ApiErrors.Problem(
                StatusCodes.Status404NotFound,
                "job_not_found",
                "Job not found",
                $"No job exists with ID '{id}'.")
            : Results.Ok(ApiResponseMapping.ToResponse(job));
    }

    private static bool TryParseTaskType(string value, out ProcessingTaskType taskType) =>
        Enum.TryParse(value, ignoreCase: true, out taskType) && Enum.IsDefined(taskType);
}
