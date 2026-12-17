namespace AsyncVideoProcessing.Shared.Messaging;

public sealed record VideoProcessingRequestedMessage(
    Guid MessageId,
    Guid JobId,
    Guid VideoId,
    string TaskType,
    DateTimeOffset CreatedAt,
    string CorrelationId);
