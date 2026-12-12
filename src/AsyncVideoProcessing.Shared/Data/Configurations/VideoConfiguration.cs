using AsyncVideoProcessing.Shared.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AsyncVideoProcessing.Shared.Data.Configurations;

public sealed class VideoConfiguration : IEntityTypeConfiguration<Video>
{
    public void Configure(EntityTypeBuilder<Video> builder)
    {
        builder.ToTable("videos", table =>
        {
            table.HasCheckConstraint("ck_videos_file_size", "file_size >= 0");
            table.HasCheckConstraint("ck_videos_duration", "duration IS NULL OR duration >= 0");
            table.HasCheckConstraint(
                "ck_videos_dimensions",
                "(width IS NULL OR width > 0) AND (height IS NULL OR height > 0)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.OriginalFileName).HasColumnName("original_file_name").HasMaxLength(255).IsRequired();
        builder.Property(x => x.StoredFileName).HasColumnName("stored_file_name").HasMaxLength(255).IsRequired();
        builder.Property(x => x.OriginalFilePath).HasColumnName("original_file_path").HasMaxLength(1024).IsRequired();
        builder.Property(x => x.ContentType).HasColumnName("content_type").HasMaxLength(100).IsRequired();
        builder.Property(x => x.FileExtension).HasColumnName("file_extension").HasMaxLength(20).IsRequired();
        builder.Property(x => x.FileSize).HasColumnName("file_size");
        builder.Property(x => x.Duration).HasColumnName("duration");
        builder.Property(x => x.Width).HasColumnName("width");
        builder.Property(x => x.Height).HasColumnName("height");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.HasIndex(x => x.CreatedAt).HasDatabaseName("ix_videos_created_at");
    }
}
