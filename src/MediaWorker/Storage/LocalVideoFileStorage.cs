using MediaWorker.Configuration;
using Microsoft.Extensions.Options;

namespace MediaWorker.Storage;

public sealed class LocalVideoFileStorage : IVideoFileStorage
{
    private readonly string _rootPath;
    private readonly string _rootPathWithSeparator;
    private readonly StringComparison _pathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public LocalVideoFileStorage(IOptions<WorkerOptions> options, IHostEnvironment environment)
    {
        var configuredPath = options.Value.StorageRootPath;
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            throw new InvalidOperationException("MediaWorker:StorageRootPath must be configured.");
        }

        _rootPath = Path.GetFullPath(
            Path.IsPathRooted(configuredPath)
                ? configuredPath
                : Path.Combine(environment.ContentRootPath, configuredPath));
        _rootPathWithSeparator = Path.TrimEndingDirectorySeparator(_rootPath) + Path.DirectorySeparatorChar;
    }

    public string ResolveSourcePath(string relativePath) => ResolvePath(relativePath);

    public string CreateThumbnailPath(Guid jobId)
    {
        var relativePath = Path.Combine("outputs", $"{jobId:N}_thumbnail.jpg");
        var path = ResolvePath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    public string GetRelativePath(string absolutePath)
    {
        var fullPath = Path.GetFullPath(absolutePath);
        EnsureInsideRoot(fullPath);
        return Path.GetRelativePath(_rootPath, fullPath);
    }

    public Task DeleteAsync(string absolutePath)
    {
        var fullPath = Path.GetFullPath(absolutePath);
        EnsureInsideRoot(fullPath);
        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
        }

        return Task.CompletedTask;
    }

    private string ResolvePath(string relativePath)
    {
        if (Path.IsPathRooted(relativePath))
        {
            throw new InvalidDataException("Video storage paths must be relative.");
        }

        var normalizedPath = relativePath
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);
        var fullPath = Path.GetFullPath(Path.Combine(_rootPath, normalizedPath));
        EnsureInsideRoot(fullPath);
        return fullPath;
    }

    private void EnsureInsideRoot(string fullPath)
    {
        if (!fullPath.StartsWith(_rootPathWithSeparator, _pathComparison))
        {
            throw new InvalidDataException("Video storage path resolves outside the configured root.");
        }
    }
}
