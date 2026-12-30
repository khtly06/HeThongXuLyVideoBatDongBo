using AsyncVideoProcessing.Shared.Data;
using AsyncVideoProcessing.Shared.Entities;
using MediaApi.Configuration;
using MediaApi.Contracts;
using MediaApi.Storage;
using MediaApi.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MediaApi.Endpoints;

public static class VideoEndpoints
{
    private const long MultipartOverheadAllowanceBytes = 1024 * 1024;

    public static IEndpointRouteBuilder MapVideoEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/videos").WithTags("Videos");

        group.MapPost("", UploadAsync)
            .Accepts<IFormFile>("multipart/form-data")
            .Produces<VideoResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge);

        group.MapGet("/", ListAsync)
            .Produces<PagedResponse<VideoListItemResponse>>()
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapGet("/{id:guid}", GetByIdAsync)
            .Produces<VideoResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/{id:guid}/results/{resultId:guid}/file", GetResultFileAsync)
            .WithName("GetVideoResultFile")
            .Produces(StatusCodes.Status200OK, contentType: "image/jpeg")
            .ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }

    private static async Task<IResult> UploadAsync(
        HttpRequest request,
        MediaDbContext dbContext,
        IVideoStorage storage,
        IOptions<VideoStorageOptions> storageOptions,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        var maxUploadBytes = storageOptions.Value.MaxUploadSizeBytes;
        var maxRequestBytes = checked(maxUploadBytes + MultipartOverheadAllowanceBytes);
        if (request.ContentLength > maxRequestBytes)
        {
            return ApiErrors.Problem(
                StatusCodes.Status413PayloadTooLarge,
                "upload_too_large",
                "Video is too large",
                $"The maximum video size is {maxUploadBytes} bytes.");
        }

        if (!request.HasFormContentType
            || request.ContentType?.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase) != true)
        {
            return ApiErrors.Problem(
                StatusCodes.Status400BadRequest,
                "multipart_required",
                "Multipart form data required",
                "Upload a video using multipart/form-data with a file field named 'file'.");
        }

        IFormCollection form;
        try
        {
            form = await request.ReadFormAsync(cancellationToken);
        }
        catch (InvalidDataException)
        {
            return ApiErrors.Problem(
                StatusCodes.Status400BadRequest,
                "invalid_multipart",
                "Invalid multipart request",
                "The request body is not a valid multipart form.");
        }

        if (form.Files.Count > 1)
        {
            return ApiErrors.Problem(
                StatusCodes.Status400BadRequest,
                "multiple_files_not_allowed",
                "Only one video file is allowed",
                "Provide exactly one video file in the 'file' form field.");
        }

        var file = form.Files.GetFile("file");
        if (file is null)
        {
            return ApiErrors.Problem(
                StatusCodes.Status400BadRequest,
                "file_required",
                "Video file required",
                "Provide one video file in the 'file' form field.");
        }

        if (file.Length == 0)
        {
            return ApiErrors.Problem(
                StatusCodes.Status400BadRequest,
                "empty_file",
                "Video file is empty",
                "The uploaded video must not be empty.");
        }

        if (file.Length > maxUploadBytes)
        {
            return ApiErrors.Problem(
                StatusCodes.Status413PayloadTooLarge,
                "upload_too_large",
                "Video is too large",
                $"The maximum video size is {maxUploadBytes} bytes.");
        }

        var originalFileName = SanitizeOriginalFileName(file.FileName);
        if (string.IsNullOrWhiteSpace(originalFileName) || originalFileName.Length > 255)
        {
            return ApiErrors.Problem(
                StatusCodes.Status400BadRequest,
                "invalid_file_name",
                "Invalid file name",
                "The uploaded file must have a name no longer than 255 characters.");
        }

        var header = new byte[12];
        var headerLength = await ReadHeaderAsync(file, header, cancellationToken);
        var format = VideoSignatureValidator.Detect(header, headerLength);
        if (format is null)
        {
            return ApiErrors.Problem(
                StatusCodes.Status400BadRequest,
                "unsupported_video_format",
                "Unsupported video format",
                "The file signature must identify an MP4, MOV, AVI, or MKV video.");
        }

        var videoId = Guid.NewGuid();
        await using var source = file.OpenReadStream();
        var storedFile = await storage.SaveAsync(videoId, format.Extension, source, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var video = new Video
        {
            Id = videoId,
            OriginalFileName = originalFileName,
            StoredFileName = storedFile.FileName,
            OriginalFilePath = storedFile.RelativePath,
            ContentType = format.ContentType,
            FileExtension = format.Extension,
            FileSize = file.Length,
            CreatedAt = now
        };

        var persisted = false;
        try
        {
            dbContext.Videos.Add(video);
            await dbContext.SaveChangesAsync(cancellationToken);
            persisted = true;
        }
        finally
        {
            if (!persisted)
            {
                await storage.DeleteAsync(storedFile.RelativePath);
            }
        }

        logger.LogInformation("Stored video {VideoId} ({FileSize} bytes)", video.Id, video.FileSize);
        return Results.Created($"/videos/{video.Id}", ApiResponseMapping.ToResponse(video));
    }

    private static async Task<IResult> ListAsync(
        MediaDbContext dbContext,
        int page = 1,
        int pageSize = 20,
        string? status = null,
        string? taskType = null,
        string? search = null,
        string sortOrder = "desc",
        CancellationToken cancellationToken = default)
    {
        if (page < 1 || pageSize is < 1 or > 100 || (long)(page - 1) * pageSize > int.MaxValue)
        {
            return ApiErrors.Problem(
                StatusCodes.Status400BadRequest,
                "invalid_pagination",
                "Invalid pagination",
                "Page must be positive and pageSize must be between 1 and 100.");
        }

        ProcessingJobStatus? selectedStatus = null;
        if (status is not null)
        {
            if (!TryParseEnum(status, out ProcessingJobStatus parsedStatus))
            {
                return ApiErrors.Problem(
                    StatusCodes.Status400BadRequest,
                    "invalid_status",
                    "Invalid job status",
                    "Status must be Pending, Processing, Completed, Failed, Retry, or Cancelled.");
            }

            selectedStatus = parsedStatus;
        }

        ProcessingTaskType? selectedTaskType = null;
        if (taskType is not null)
        {
            if (!TryParseEnum(taskType, out ProcessingTaskType parsedTaskType))
            {
                return ApiErrors.Problem(
                    StatusCodes.Status400BadRequest,
                    "invalid_task_type",
                    "Invalid task type",
                    "TaskType must be Thumbnail, Metadata, or Transcode.");
            }

            selectedTaskType = parsedTaskType;
        }

        if (!string.Equals(sortOrder, "asc", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(sortOrder, "desc", StringComparison.OrdinalIgnoreCase))
        {
            return ApiErrors.Problem(
                StatusCodes.Status400BadRequest,
                "invalid_sort_order",
                "Invalid sort order",
                "SortOrder must be 'asc' or 'desc'.");
        }

        var query = dbContext.Videos.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var normalizedSearch = search.Trim();
            var pattern = $"%{EscapeLikePattern(normalizedSearch)}%";
            query = query.Where(video => EF.Functions.ILike(video.OriginalFileName, pattern, "\\"));
        }

        if (selectedStatus.HasValue && selectedTaskType.HasValue)
        {
            query = query.Where(video => video.Jobs.Any(job =>
                job.Status == selectedStatus.Value && job.TaskType == selectedTaskType.Value));
        }
        else if (selectedStatus.HasValue)
        {
            query = query.Where(video => video.Jobs.Any(job => job.Status == selectedStatus.Value));
        }
        else if (selectedTaskType.HasValue)
        {
            query = query.Where(video => video.Jobs.Any(job => job.TaskType == selectedTaskType.Value));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        IOrderedQueryable<Video> orderedQuery = string.Equals(sortOrder, "asc", StringComparison.OrdinalIgnoreCase)
            ? query.OrderBy(video => video.CreatedAt).ThenBy(video => video.Id)
            : query.OrderByDescending(video => video.CreatedAt).ThenByDescending(video => video.Id);

        var items = await orderedQuery
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(video => new VideoListItemResponse(
                video.Id,
                video.OriginalFileName,
                video.ContentType,
                video.FileExtension,
                video.FileSize,
                video.CreatedAt,
                video.Jobs.Count,
                video.Jobs
                    .OrderByDescending(job => job.CreatedAt)
                    .Select(job => (ProcessingJobStatus?)job.Status)
                    .FirstOrDefault()))
            .ToListAsync(cancellationToken);

        return Results.Ok(new PagedResponse<VideoListItemResponse>(
            items,
            page,
            pageSize,
            totalCount,
            (int)Math.Ceiling(totalCount / (double)pageSize)));
    }

    private static async Task<IResult> GetByIdAsync(
        Guid id,
        MediaDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var video = await dbContext.Videos
            .AsNoTracking()
            .Include(item => item.Jobs)
            .ThenInclude(job => job.Results)
            .SingleOrDefaultAsync(item => item.Id == id, cancellationToken);

        return video is null
            ? ApiErrors.Problem(
                StatusCodes.Status404NotFound,
                "video_not_found",
                "Video not found",
                $"No video exists with ID '{id}'.")
            : Results.Ok(ApiResponseMapping.ToResponse(video));
    }

    private static async Task<IResult> GetResultFileAsync(
        Guid id,
        Guid resultId,
        MediaDbContext dbContext,
        IVideoStorage storage,
        CancellationToken cancellationToken)
    {
        var result = await dbContext.JobResults
            .AsNoTracking()
            .Where(item => item.Id == resultId
                && item.Job.VideoId == id
                && item.ResultType == "Thumbnail"
                && item.OutputFilePath != null)
            .Select(item => item.OutputFilePath)
            .SingleOrDefaultAsync(cancellationToken);
        if (result is null)
        {
            return ApiErrors.Problem(
                StatusCodes.Status404NotFound,
                "result_file_not_found",
                "Result file not found",
                "No thumbnail file exists for this video and result.");
        }

        var stream = storage.OpenRead(result);
        return stream is null
            ? ApiErrors.Problem(
                StatusCodes.Status404NotFound,
                "result_file_not_found",
                "Result file not found",
                "The thumbnail file is not available in storage.")
            : Results.File(stream, "image/jpeg");
    }

    private static async Task<int> ReadHeaderAsync(
        IFormFile file,
        byte[] header,
        CancellationToken cancellationToken)
    {
        await using var stream = file.OpenReadStream();
        var totalRead = 0;
        while (totalRead < header.Length)
        {
            var read = await stream.ReadAsync(header.AsMemory(totalRead), cancellationToken);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
        }

        return totalRead;
    }

    private static string SanitizeOriginalFileName(string fileName)
    {
        var safeName = Path.GetFileName(fileName.Replace('\\', '/'));
        return new string(safeName.Where(character => !char.IsControl(character)).ToArray()).Trim();
    }

    private static string EscapeLikePattern(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    private static bool TryParseEnum<TEnum>(string value, out TEnum result)
        where TEnum : struct, Enum =>
        Enum.TryParse(value, ignoreCase: true, out result) && Enum.IsDefined(result);
}
