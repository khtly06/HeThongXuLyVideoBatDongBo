using AsyncVideoProcessing.Shared.Entities;
using Microsoft.EntityFrameworkCore;

namespace AsyncVideoProcessing.Shared.Data;

public sealed class MediaDbContext(DbContextOptions<MediaDbContext> options) : DbContext(options)
{
    public DbSet<Video> Videos => Set<Video>();
    public DbSet<ProcessingJob> Jobs => Set<ProcessingJob>();
    public DbSet<JobResult> JobResults => Set<JobResult>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(MediaDbContext).Assembly);
    }
}
