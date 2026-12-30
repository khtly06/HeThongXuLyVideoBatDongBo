using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AsyncVideoProcessing.Shared.Data;
using AsyncVideoProcessing.Shared.Entities;
using AsyncVideoProcessing.Shared.Messaging;
using MediaApi.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MediaDatabase.IntegrationTests;

public sealed class MediaApiEndpointTests(ApiApplicationFactory factory) : IClassFixture<ApiApplicationFactory>
{
    private static readonly JsonSerializerOptions ResponseJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Theory]
    [InlineData("mp4", ".mp4", "video/mp4")]
    [InlineData("mov", ".mov", "video/quicktime")]
    [InlineData("avi", ".avi", "video/x-msvideo")]
    [InlineData("mkv", ".mkv", "video/x-matroska")]
    public async Task Upload_accepts_supported_video_and_uses_safe_storage_name(
        string format,
        string expectedExtension,
        string expectedContentType)
    {
        using var client = await CreateClientAsync();
        var response = await UploadAsync(client, CreateVideoBytes(format), @"..\..\safe-name.mp4");
        Guid? videoId = null;

        try
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var video = await response.Content.ReadFromJsonAsync<VideoResponse>(ResponseJsonOptions);
            Assert.NotNull(video);
            videoId = video.Id;
            Assert.Equal("safe-name.mp4", video.OriginalFileName);
            Assert.Equal(expectedContentType, video.ContentType);
            Assert.Equal(expectedExtension, video.FileExtension);
            Assert.Empty(video.Jobs);
            Assert.Equal($"{video.Id:N}{expectedExtension}", video.StoredFileName);
            Assert.True(File.Exists(Path.Combine(factory.StorageRoot, video.OriginalFilePath)));

            await using var scope = factory.Services.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
            var persistedVideo = await dbContext.Videos.SingleAsync(item => item.Id == video.Id);
            Assert.Equal(video.FileSize, persistedVideo.FileSize);
            Assert.Equal(video.OriginalFilePath, persistedVideo.OriginalFilePath);
        }
        finally
        {
            response.Dispose();
            if (videoId.HasValue)
            {
                await DeleteVideoAsync(videoId.Value);
            }
        }
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("avif")]
    public async Task Upload_rejects_unsupported_file_signature(string format)
    {
        using var client = await CreateClientAsync();
        var bytes = format == "avif"
            ? CreateIsoBmffBytes("avif")
            : Encoding.UTF8.GetBytes("not a video");
        using var response = await UploadAsync(client, bytes, "fake.mp4");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("unsupported_video_format", await ReadProblemCodeAsync(response));
    }

    [Fact]
    public async Task Upload_rejects_multiple_files()
    {
        using var client = await CreateClientAsync();
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(CreateVideoBytes("mp4")), "file", "first.mp4");
        form.Add(new ByteArrayContent(CreateVideoBytes("mp4")), "file", "second.mp4");
        using var response = await client.PostAsync("/videos", form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("multiple_files_not_allowed", await ReadProblemCodeAsync(response));
    }

    [Fact]
    public async Task Upload_rejects_file_over_configured_limit()
    {
        using var client = await CreateClientAsync();
        using var response = await UploadAsync(client, CreateVideoBytes("mp4", 1025), "large.mp4");

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("upload_too_large", await ReadProblemCodeAsync(response));
    }

    [Fact]
    public async Task Create_job_returns_accepted_and_stores_job_with_outbox_message()
    {
        using var client = await CreateClientAsync();
        var videoId = await CreateVideoAsync();
        Guid? jobId = null;

        try
        {
            using var response = await client.PostAsJsonAsync(
                $"/videos/{videoId}/jobs",
                new CreateJobRequest("Thumbnail"));

            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            Assert.NotNull(response.Headers.Location);
            var job = await response.Content.ReadFromJsonAsync<JobResponse>(ResponseJsonOptions);
            Assert.NotNull(job);
            jobId = job.Id;
            Assert.Equal(videoId, job.VideoId);
            Assert.Equal("Thumbnail", job.TaskType);
            Assert.Equal("Pending", job.Status);
            Assert.Equal(0, job.Progress);

            await using var scope = factory.Services.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
            var outboxMessage = (await dbContext.OutboxMessages.ToListAsync())
                .Single(message => message.Payload.Contains(job.Id.ToString()));
            Assert.Equal("VideoProcessingRequested", outboxMessage.EventType);
            Assert.Equal(OutboxStatus.Pending, outboxMessage.Status);
            var queuedMessage = JsonSerializer.Deserialize<VideoProcessingRequestedMessage>(outboxMessage.Payload);
            Assert.NotNull(queuedMessage);
            Assert.Equal(outboxMessage.Id, queuedMessage.MessageId);
            Assert.Equal(job.Id, queuedMessage.JobId);
            Assert.Equal(videoId, queuedMessage.VideoId);
            Assert.Equal("Thumbnail", queuedMessage.TaskType);
            Assert.NotEmpty(queuedMessage.CorrelationId);
        }
        finally
        {
            await DeleteVideoAsync(videoId, jobId);
        }
    }

    [Fact]
    public async Task Create_job_returns_not_found_for_missing_video()
    {
        using var client = await CreateClientAsync();
        using var response = await client.PostAsJsonAsync(
            $"/videos/{Guid.NewGuid()}/jobs",
            new CreateJobRequest("Metadata"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("video_not_found", await ReadProblemCodeAsync(response));
    }

    [Theory]
    [InlineData("Unknown", "invalid_task_type")]
    [InlineData("Transcode", "unsupported_task_type")]
    public async Task Create_job_rejects_invalid_or_unsupported_task_type(string taskType, string expectedCode)
    {
        using var client = await CreateClientAsync();
        var videoId = await CreateVideoAsync();

        try
        {
            using var response = await client.PostAsJsonAsync(
                $"/videos/{videoId}/jobs",
                new CreateJobRequest(taskType));

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(expectedCode, await ReadProblemCodeAsync(response));
        }
        finally
        {
            await DeleteVideoAsync(videoId);
        }
    }

    [Fact]
    public async Task Video_list_filters_and_detail_returns_jobs_and_results()
    {
        using var client = await CreateClientAsync();
        var videoId = await CreateVideoAsync(DateTimeOffset.UtcNow.AddMinutes(-1));
        var secondVideoId = await CreateVideoAsync(DateTimeOffset.UtcNow);
        var jobId = Guid.NewGuid();
        var secondJobId = Guid.NewGuid();

        try
        {
            await CreateJobWithResultAsync(videoId, jobId);
            await CreateJobWithResultAsync(secondVideoId, secondJobId);
            using var listResponse = await client.GetAsync(
                "/videos?page=1&pageSize=1&status=Pending&taskType=Metadata&sortOrder=asc");
            Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
            var page = await listResponse.Content.ReadFromJsonAsync<PagedResponse<VideoListItemResponse>>(
                ResponseJsonOptions);
            Assert.NotNull(page);
            var listItem = Assert.Single(page.Items);
            Assert.Equal(videoId, listItem.Id);
            Assert.Equal(1, listItem.JobCount);
            Assert.Equal(ProcessingJobStatus.Pending, listItem.LatestJobStatus);
            Assert.Equal(2, page.TotalCount);
            Assert.Equal(2, page.TotalPages);

            using var detailResponse = await client.GetAsync($"/videos/{videoId}");
            Assert.Equal(HttpStatusCode.OK, detailResponse.StatusCode);
            var video = await detailResponse.Content.ReadFromJsonAsync<VideoResponse>(ResponseJsonOptions);
            Assert.NotNull(video);
            var job = Assert.Single(video.Jobs);
            Assert.Equal(jobId, job.Id);
            Assert.Equal("metadata", job.Results.Single().ResultType.ToLowerInvariant());
        }
        finally
        {
            await DeleteVideoAsync(videoId);
            await DeleteVideoAsync(secondVideoId);
        }
    }

    [Fact]
    public async Task Job_status_endpoint_returns_persisted_status_and_result()
    {
        using var client = await CreateClientAsync();
        var videoId = await CreateVideoAsync();
        var jobId = Guid.NewGuid();

        try
        {
            await CreateJobWithResultAsync(videoId, jobId);
            using var response = await client.GetAsync($"/jobs/{jobId}");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var job = await response.Content.ReadFromJsonAsync<JobResponse>(ResponseJsonOptions);
            Assert.NotNull(job);
            Assert.Equal(videoId, job.VideoId);
            Assert.Equal("Pending", job.Status);
            Assert.Single(job.Results);
        }
        finally
        {
            await DeleteVideoAsync(videoId);
        }
    }

    [Fact]
    public async Task Dashboard_summary_counts_persisted_videos_and_job_statuses()
    {
        using var client = await CreateClientAsync();
        using var baselineResponse = await client.GetAsync("/dashboard/summary");
        Assert.Equal(HttpStatusCode.OK, baselineResponse.StatusCode);
        var baseline = await baselineResponse.Content.ReadFromJsonAsync<DashboardResponse>(ResponseJsonOptions);
        Assert.NotNull(baseline);

        var videoId = await CreateVideoAsync();
        try
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
            var now = DateTimeOffset.UtcNow;
            dbContext.Jobs.AddRange(
                CreateJob(videoId, ProcessingJobStatus.Pending, now),
                CreateJob(videoId, ProcessingJobStatus.Processing, now),
                CreateJob(videoId, ProcessingJobStatus.Completed, now),
                CreateJob(videoId, ProcessingJobStatus.Failed, now));
            await dbContext.SaveChangesAsync();

            using var response = await client.GetAsync("/dashboard/summary");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var summary = await response.Content.ReadFromJsonAsync<DashboardResponse>(ResponseJsonOptions);
            Assert.NotNull(summary);
            Assert.Equal(baseline.TotalVideos + 1, summary.TotalVideos);
            Assert.Equal(baseline.TotalJobs + 4, summary.TotalJobs);
            Assert.Equal(baseline.PendingJobs + 1, summary.PendingJobs);
            Assert.Equal(baseline.ProcessingJobs + 1, summary.ProcessingJobs);
            Assert.Equal(baseline.CompletedJobs + 1, summary.CompletedJobs);
            Assert.Equal(baseline.FailedJobs + 1, summary.FailedJobs);
        }
        finally
        {
            await DeleteVideoAsync(videoId);
        }
    }

    [Fact]
    public async Task Thumbnail_result_file_endpoint_serves_only_persisted_file_for_video()
    {
        using var client = await CreateClientAsync();
        var videoId = await CreateVideoAsync();
        var jobId = Guid.NewGuid();
        var resultId = Guid.NewGuid();
        const string relativePath = "outputs/api-test-thumbnail.jpg";
        var absolutePath = Path.Combine(factory.StorageRoot, "outputs", "api-test-thumbnail.jpg");
        var imageBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 };
        Directory.CreateDirectory(Path.GetDirectoryName(absolutePath)!);
        await File.WriteAllBytesAsync(absolutePath, imageBytes);

        try
        {
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
                dbContext.Jobs.Add(new ProcessingJob
                {
                    Id = jobId,
                    VideoId = videoId,
                    TaskType = ProcessingTaskType.Thumbnail,
                    Status = ProcessingJobStatus.Completed,
                    Progress = 100,
                    AttemptCount = 1,
                    MaxAttempts = 3,
                    CreatedAt = DateTimeOffset.UtcNow,
                    CompletedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow,
                    Results =
                    [
                        new JobResult
                        {
                            Id = resultId,
                            ResultType = "Thumbnail",
                            OutputFilePath = relativePath,
                            CreatedAt = DateTimeOffset.UtcNow
                        }
                    ]
                });
                await dbContext.SaveChangesAsync();
            }

            using var response = await client.GetAsync(
                $"/videos/{videoId}/results/{resultId}/file");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(imageBytes, await response.Content.ReadAsByteArrayAsync());

            using var wrongVideoResponse = await client.GetAsync(
                $"/videos/{Guid.NewGuid()}/results/{resultId}/file");
            Assert.Equal(HttpStatusCode.NotFound, wrongVideoResponse.StatusCode);
        }
        finally
        {
            await DeleteVideoAsync(videoId);
            File.Delete(absolutePath);
        }
    }

    [Fact]
    public async Task Web_client_origin_is_allowed_by_api_cors_policy()
    {
        using var client = await CreateClientAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/dashboard/summary");
        request.Headers.Add("Origin", "http://localhost:8080");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            "http://localhost:8080",
            Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
    }

    [Fact]
    public async Task Video_list_search_filters_by_original_file_name_on_the_server()
    {
        using var client = await CreateClientAsync();
        var matchingVideoId = await CreateVideoAsync(originalFileName: "demo-matching-video.mp4");
        var otherVideoId = await CreateVideoAsync(originalFileName: "unrelated-video.mp4");
        try
        {
            using var response = await client.GetAsync("/videos?search=MATCHING&page=1&pageSize=10");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var page = await response.Content.ReadFromJsonAsync<PagedResponse<VideoListItemResponse>>(
                ResponseJsonOptions);
            Assert.NotNull(page);
            Assert.Equal(1, page.TotalCount);
            Assert.Equal(matchingVideoId, Assert.Single(page.Items).Id);
        }
        finally
        {
            await DeleteVideoAsync(matchingVideoId);
            await DeleteVideoAsync(otherVideoId);
        }
    }

    private static ProcessingJob CreateJob(
        Guid videoId,
        ProcessingJobStatus status,
        DateTimeOffset now) =>
        new()
        {
            Id = Guid.NewGuid(),
            VideoId = videoId,
            TaskType = ProcessingTaskType.Metadata,
            Status = status,
            Progress = status == ProcessingJobStatus.Completed ? 100 : 0,
            AttemptCount = 0,
            MaxAttempts = 3,
            CreatedAt = now,
            UpdatedAt = now,
            CompletedAt = status == ProcessingJobStatus.Completed || status == ProcessingJobStatus.Failed
                ? now
                : null
        };

    private async Task<HttpClient> CreateClientAsync()
    {
        var client = factory.CreateClient();
        await factory.EnsureDatabaseAsync();
        return client;
    }

    private async Task<Guid> CreateVideoAsync(
        DateTimeOffset? createdAt = null,
        string originalFileName = "api-test.mp4")
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
        var video = new Video
        {
            Id = Guid.NewGuid(),
            OriginalFileName = originalFileName,
            StoredFileName = $"{Guid.NewGuid():N}.mp4",
            OriginalFilePath = "originals/api-test.mp4",
            ContentType = "video/mp4",
            FileExtension = ".mp4",
            FileSize = 1024,
            CreatedAt = createdAt ?? DateTimeOffset.UtcNow
        };
        dbContext.Videos.Add(video);
        await dbContext.SaveChangesAsync();
        return video.Id;
    }

    private async Task CreateJobWithResultAsync(Guid videoId, Guid jobId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
        var now = DateTimeOffset.UtcNow;
        dbContext.Jobs.Add(new ProcessingJob
        {
            Id = jobId,
            VideoId = videoId,
            TaskType = ProcessingTaskType.Metadata,
            Status = ProcessingJobStatus.Pending,
            Progress = 0,
            AttemptCount = 0,
            MaxAttempts = 3,
            CreatedAt = now,
            UpdatedAt = now,
            Results =
            [
                new JobResult
                {
                    Id = Guid.NewGuid(),
                    ResultType = "Metadata",
                    ResultData = """{"duration":10}""",
                    CreatedAt = now
                }
            ]
        });
        await dbContext.SaveChangesAsync();
    }

    private async Task DeleteVideoAsync(Guid videoId, Guid? jobId = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MediaDbContext>();

        if (jobId.HasValue)
        {
            var outboxMessages = await dbContext.OutboxMessages.ToListAsync();
            dbContext.OutboxMessages.RemoveRange(
                outboxMessages.Where(message => message.Payload.Contains(jobId.Value.ToString())));
        }

        await dbContext.Videos
            .Where(video => video.Id == videoId)
            .ExecuteDeleteAsync();
        await dbContext.SaveChangesAsync();
    }

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, byte[] bytes, string fileName)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(bytes), "file", fileName);
        return await client.PostAsync("/videos", form);
    }

    private static byte[] CreateVideoBytes(string format, int length = 32)
    {
        switch (format)
        {
            case "mp4":
                return CreateIsoBmffBytes("isom", length);
            case "mov":
                return CreateIsoBmffBytes("qt  ", length);
            case "avi":
                var aviBytes = new byte[length];
                Encoding.ASCII.GetBytes("RIFF").CopyTo(aviBytes, 0);
                Encoding.ASCII.GetBytes("AVI ").CopyTo(aviBytes, 8);
                return aviBytes;
            case "mkv":
                var mkvBytes = new byte[length];
                new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }.CopyTo(mkvBytes, 0);
                return mkvBytes;
            default:
                throw new ArgumentOutOfRangeException(nameof(format));
        }
    }

    private static byte[] CreateIsoBmffBytes(string brand, int length = 32)
    {
        var bytes = new byte[length];
        Encoding.ASCII.GetBytes("ftyp").CopyTo(bytes, 4);
        Encoding.ASCII.GetBytes(brand).CopyTo(bytes, 8);
        return bytes;
    }

    private static async Task<string?> ReadProblemCodeAsync(HttpResponseMessage response)
    {
        using var document = await System.Text.Json.JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync());
        return document.RootElement.GetProperty("code").GetString();
    }
}
