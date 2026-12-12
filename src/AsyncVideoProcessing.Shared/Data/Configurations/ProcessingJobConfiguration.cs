using AsyncVideoProcessing.Shared.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AsyncVideoProcessing.Shared.Data.Configurations;

public sealed class ProcessingJobConfiguration : IEntityTypeConfiguration<ProcessingJob>
{
    public void Configure(EntityTypeBuilder<ProcessingJob> builder)
    {
        builder.ToTable("jobs", table =>
        {
            table.HasCheckConstraint("ck_jobs_progress", "progress >= 0 AND progress <= 100");
            table.HasCheckConstraint("ck_jobs_attempt_count", "attempt_count >= 0");
            table.HasCheckConstraint("ck_jobs_max_attempts", "max_attempts > 0");
            table.HasCheckConstraint(
                "ck_jobs_task_type",
                "task_type IN ('Thumbnail', 'Metadata', 'Transcode')");
            table.HasCheckConstraint(
                "ck_jobs_status",
                "status IN ('Pending', 'Processing', 'Completed', 'Failed', 'Retry', 'Cancelled')");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.VideoId).HasColumnName("video_id");
        builder.Property(x => x.TaskType).HasColumnName("task_type").HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Progress).HasColumnName("progress");
        builder.Property(x => x.AttemptCount).HasColumnName("attempt_count");
        builder.Property(x => x.MaxAttempts).HasColumnName("max_attempts");
        builder.Property(x => x.ErrorMessage).HasColumnName("error_message");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.StartedAt).HasColumnName("started_at");
        builder.Property(x => x.CompletedAt).HasColumnName("completed_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        builder.Property(x => x.LeaseExpiresAt).HasColumnName("lease_expires_at");
        builder.HasIndex(x => x.VideoId).HasDatabaseName("ix_jobs_video_id");
        builder.HasIndex(x => x.Status).HasDatabaseName("ix_jobs_status");
        builder.HasIndex(x => x.TaskType).HasDatabaseName("ix_jobs_task_type");
        builder.HasOne(x => x.Video)
            .WithMany(x => x.Jobs)
            .HasForeignKey(x => x.VideoId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
