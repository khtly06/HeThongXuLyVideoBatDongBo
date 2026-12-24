namespace MediaWorker.Storage;

public interface IVideoFileStorage
{
    string ResolveSourcePath(string relativePath);
    string CreateThumbnailPath(Guid jobId);
    string GetRelativePath(string absolutePath);
    Task DeleteAsync(string absolutePath);
}
