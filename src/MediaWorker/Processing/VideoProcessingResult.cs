namespace MediaWorker.Processing;

public sealed record VideoProcessingResult(
    string ResultType,
    string? OutputFilePath,
    string ResultData,
    VideoMetadata? Metadata,
    string? CreatedOutputAbsolutePath);
