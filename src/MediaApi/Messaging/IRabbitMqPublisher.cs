using AsyncVideoProcessing.Shared.Messaging;

namespace MediaApi.Messaging;

public interface IRabbitMqPublisher
{
    Task PublishAsync(VideoProcessingRequestedMessage message, CancellationToken cancellationToken);
}
