using AsyncVideoProcessing.Shared.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AsyncVideoProcessing.Shared.Data.Configurations;

public sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("outbox_messages", table =>
        {
            table.HasCheckConstraint("ck_outbox_retry_count", "retry_count >= 0");
            table.HasCheckConstraint(
                "ck_outbox_status",
                "status IN ('Pending', 'Published', 'Failed')");
            table.HasCheckConstraint(
                "ck_outbox_published_at",
                "status <> 'Published' OR published_at IS NOT NULL");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.EventType).HasColumnName("event_type").HasMaxLength(100).IsRequired();
        builder.Property(x => x.Payload).HasColumnName("payload").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.PublishedAt).HasColumnName("published_at");
        builder.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.RetryCount).HasColumnName("retry_count");
        builder.HasIndex(x => new { x.Status, x.CreatedAt }).HasDatabaseName("ix_outbox_status_created_at");
    }
}
