namespace MediaWorker.Processing;

public sealed record VideoMetadata(
    double? DurationSeconds,
    int? Width,
    int? Height,
    string? FrameRate,
    string? Format,
    string? VideoCodec,
    string? AudioCodec,
    long FileSizeBytes);
