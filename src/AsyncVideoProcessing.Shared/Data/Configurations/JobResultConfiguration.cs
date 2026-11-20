using AsyncVideoProcessing.Shared.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AsyncVideoProcessing.Shared.Data.Configurations;

public sealed class JobResultConfiguration : IEntityTypeConfiguration<JobResult>
{
    public void Configure(EntityTypeBuilder<JobResult> builder)
    {
        builder.ToTable("job_results");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.JobId).HasColumnName("job_id");
        builder.Property(x => x.ResultType).HasColumnName("result_type").HasMaxLength(30).IsRequired();
        builder.Property(x => x.OutputFilePath).HasColumnName("output_file_path").HasMaxLength(1024);
        builder.Property(x => x.ResultData).HasColumnName("result_data").HasColumnType("jsonb");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.HasIndex(x => x.JobId).HasDatabaseName("ix_job_results_job_id");
        builder.HasOne(x => x.Job)
            .WithMany(x => x.Results)
            .HasForeignKey(x => x.JobId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
