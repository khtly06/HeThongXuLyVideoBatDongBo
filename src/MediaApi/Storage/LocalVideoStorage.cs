using MediaApi.Configuration;
using Microsoft.Extensions.Options;

namespace MediaApi.Storage;

public sealed class LocalVideoStorage : IVideoStorage
{
    private readonly string _rootPath;
    private readonly string _rootPathWithSeparator;

    public LocalVideoStorage(IOptions<VideoStorageOptions> options, IWebHostEnvironment environment)
    {
        var configuredPath = options.Value.RootPath;
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            throw new InvalidOperationException("Video storage root path must be configured.");
        }

        _rootPath = Path.GetFullPath(
            Path.IsPathRooted(configuredPath)
                ? configuredPath
                : Path.Combine(environment.ContentRootPath, configuredPath));
        _rootPathWithSeparator = _rootPath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
    }

    public async Task<StoredVideoFile> SaveAsync(
        Guid videoId,
        string extension,
        Stream content,
        CancellationToken cancellationToken)
    {
        var fileName = $"{videoId:N}{extension}";
        var relativePath = Path.Combine("originals", fileName);
        var destinationPath = ResolvePath(relativePath);
        var directoryPath = Path.GetDirectoryName(destinationPath)
            ?? throw new InvalidOperationException("Video storage directory could not be resolved.");
        Directory.CreateDirectory(directoryPath);

        var temporaryPath = Path.Combine(directoryPath, $".{Guid.NewGuid():N}.uploading");
        try
        {
            await using (var destination = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await content.CopyToAsync(destination, cancellationToken);
                await destination.FlushAsync(cancellationToken);
            }

            File.Move(temporaryPath, destinationPath);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }

        return new StoredVideoFile(relativePath, fileName);
    }

    public Task DeleteAsync(string relativePath)
    {
        var path = ResolvePath(relativePath);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return Task.CompletedTask;
    }

    public Stream? OpenRead(string relativePath)
    {
        var path = ResolvePath(relativePath);
        return File.Exists(path)
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
            : null;
    }

    private string ResolvePath(string relativePath)
    {
        if (Path.IsPathRooted(relativePath))
        {
            throw new InvalidOperationException("Video storage paths must be relative.");
        }

        var normalizedPath = relativePath
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);
        var fullPath = Path.GetFullPath(Path.Combine(_rootPath, normalizedPath));
        if (!fullPath.StartsWith(_rootPathWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Video storage path resolves outside the configured root.");
        }

        return fullPath;
    }
}
