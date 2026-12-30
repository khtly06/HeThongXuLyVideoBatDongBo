namespace MediaApi.Storage;

public interface IVideoStorage
{
    Task<StoredVideoFile> SaveAsync(
        Guid videoId,
        string extension,
        Stream content,
        CancellationToken cancellationToken);

    Task DeleteAsync(string relativePath);

    Stream? OpenRead(string relativePath);
}
