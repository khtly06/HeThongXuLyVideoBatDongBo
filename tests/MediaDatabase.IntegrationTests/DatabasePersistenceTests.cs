using AsyncVideoProcessing.Shared.Data;
using AsyncVideoProcessing.Shared.Entities;
using Microsoft.EntityFrameworkCore;

namespace MediaDatabase.IntegrationTests;

public sealed class DatabasePersistenceTests
{
    [Fact]
    public async Task Migration_persists_video_and_job_relationship()
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__PostgreSql");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Set ConnectionStrings__PostgreSql to a PostgreSQL test database before running integration tests.");
        }

        var options = new DbContextOptionsBuilder<MediaDbContext>()
            .UseNpgsql(connectionString, postgres => postgres.MigrationsAssembly("MediaApi"))
            .Options;

        await using var dbContext = new MediaDbContext(options);
        Assert.False(dbContext.Database.HasPendingModelChanges());
        await dbContext.Database.MigrateAsync();

        var checkConstraints = await dbContext.Database
            .SqlQueryRaw<string>(
                "SELECT conname AS \"Value\" FROM pg_constraint WHERE contype = 'c' AND connamespace = 'public'::regnamespace")
            .ToListAsync();
        foreach (var constraint in new[]
                 {
                     "ck_videos_file_size",
                     "ck_videos_duration",
                     "ck_videos_dimensions",
                     "ck_jobs_progress",
                     "ck_jobs_attempt_count",
                     "ck_jobs_max_attempts",
                     "ck_jobs_task_type",
                     "ck_jobs_status",
                     "ck_outbox_retry_count",
                     "ck_outbox_status",
                     "ck_outbox_published_at"
                 })
        {
            Assert.Contains(constraint, checkConstraints);
        }

        var videoId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var invalidVideo = new Video
        {
            Id = Guid.NewGuid(),
            OriginalFileName = "invalid.mp4",
            StoredFileName = "invalid.mp4",
            OriginalFilePath = "storage/original/invalid.mp4",
            ContentType = "video/mp4",
            FileExtension = ".mp4",
            FileSize = -1,
            CreatedAt = now
        };
        var video = new Video
        {
            Id = videoId,
            OriginalFileName = "integration-test.mp4",
            StoredFileName = $"{videoId:N}.mp4",
            OriginalFilePath = $"storage/original/{videoId:N}.mp4",
            ContentType = "video/mp4",
            FileExtension = ".mp4",
            FileSize = 1024,
            CreatedAt = now
        };
        var job = new ProcessingJob
        {
            Id = jobId,
            Video = video,
            TaskType = ProcessingTaskType.Metadata,
            Status = ProcessingJobStatus.Pending,
            Progress = 0,
            AttemptCount = 0,
            MaxAttempts = 3,
            CreatedAt = now,
            UpdatedAt = now
        };

        try
        {
            dbContext.Videos.Add(invalidVideo);
            await Assert.ThrowsAsync<DbUpdateException>(() => dbContext.SaveChangesAsync());
            dbContext.ChangeTracker.Clear();

            dbContext.Videos.Add(video);
            dbContext.Jobs.Add(job);
            await dbContext.SaveChangesAsync();
            dbContext.ChangeTracker.Clear();

            var persistedVideo = await dbContext.Videos
                .AsNoTracking()
                .Include(item => item.Jobs)
                .SingleAsync(item => item.Id == videoId);

            Assert.Equal("integration-test.mp4", persistedVideo.OriginalFileName);
            var persistedJob = Assert.Single(persistedVideo.Jobs);
            Assert.Equal(jobId, persistedJob.Id);
            Assert.Equal(videoId, persistedJob.VideoId);
            Assert.Equal(ProcessingTaskType.Metadata, persistedJob.TaskType);
            Assert.Equal(ProcessingJobStatus.Pending, persistedJob.Status);

            var appliedMigrations = await dbContext.Database.GetAppliedMigrationsAsync();
            Assert.Contains("20261120072129_InitialCreate", appliedMigrations);
            Assert.Contains("20261212014130_AddDatabaseConstraints", appliedMigrations);
            await dbContext.JobResults.CountAsync();
            await dbContext.OutboxMessages.CountAsync();
        }
        finally
        {
            await dbContext.Jobs.Where(item => item.Id == jobId).ExecuteDeleteAsync();
            await dbContext.Videos.Where(item => item.Id == videoId).ExecuteDeleteAsync();
        }
    }
}
