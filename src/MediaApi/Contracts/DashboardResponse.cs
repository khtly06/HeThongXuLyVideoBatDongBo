namespace MediaApi.Contracts;

public sealed record DashboardResponse(
    int TotalVideos,
    int TotalJobs,
    int PendingJobs,
    int ProcessingJobs,
    int CompletedJobs,
    int FailedJobs);
