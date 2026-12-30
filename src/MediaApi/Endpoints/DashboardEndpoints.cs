using AsyncVideoProcessing.Shared.Data;
using AsyncVideoProcessing.Shared.Entities;
using MediaApi.Contracts;
using Microsoft.EntityFrameworkCore;

namespace MediaApi.Endpoints;

public static class DashboardEndpoints
{
    public static IEndpointRouteBuilder MapDashboardEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/dashboard/summary", GetSummaryAsync)
            .WithTags("Dashboard")
            .Produces<DashboardResponse>();

        return endpoints;
    }

    private static async Task<IResult> GetSummaryAsync(
        MediaDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var totalVideos = await dbContext.Videos.CountAsync(cancellationToken);
        var jobCounts = await dbContext.Jobs
            .GroupBy(job => job.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToDictionaryAsync(item => item.Status, item => item.Count, cancellationToken);

        return Results.Ok(new DashboardResponse(
            totalVideos,
            jobCounts.Values.Sum(),
            jobCounts.GetValueOrDefault(ProcessingJobStatus.Pending),
            jobCounts.GetValueOrDefault(ProcessingJobStatus.Processing),
            jobCounts.GetValueOrDefault(ProcessingJobStatus.Completed),
            jobCounts.GetValueOrDefault(ProcessingJobStatus.Failed)));
    }
}
