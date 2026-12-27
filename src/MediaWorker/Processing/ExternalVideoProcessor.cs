using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using AsyncVideoProcessing.Shared.Entities;
using MediaWorker.Configuration;
using MediaWorker.Storage;
using Microsoft.Extensions.Options;

namespace MediaWorker.Processing;

public sealed class ExternalVideoProcessor(
    IOptions<WorkerOptions> options,
    IVideoFileStorage storage,
    ILogger<ExternalVideoProcessor> logger) : IVideoProcessor
{
    public async Task VerifyToolsAsync(CancellationToken cancellationToken)
    {
        await RunVersionCheckAsync(options.Value.FfmpegPath, "FFmpeg", cancellationToken);
        await RunVersionCheckAsync(options.Value.FfprobePath, "FFprobe", cancellationToken);
    }

    public async Task<VideoProcessingResult> ProcessAsync(
        ProcessingTaskType taskType,
        Guid jobId,
        string sourcePath,
        long sourceFileSize,
        Func<int, CancellationToken, Task> reportProgressAsync,
        CancellationToken cancellationToken)
    {
        var metadata = await ProbeAsync(sourcePath, sourceFileSize, cancellationToken);
        if (taskType == ProcessingTaskType.Metadata)
        {
            return new VideoProcessingResult(
                "Metadata",
                null,
                JsonSerializer.Serialize(metadata),
                metadata,
                null);
        }

        if (taskType != ProcessingTaskType.Thumbnail)
        {
            throw new InvalidDataException($"Task type '{taskType}' is not supported by MediaWorker.");
        }

        var outputPath = storage.CreateThumbnailPath(jobId);
        try
        {
            var seekTime = Math.Min(1d, Math.Max(0d, (metadata.DurationSeconds ?? 0d) / 2d));
            var arguments = new[]
            {
                "-hide_banner", "-loglevel", "error", "-nostats", "-progress", "pipe:1",
                "-ss", seekTime.ToString("0.###", CultureInfo.InvariantCulture),
                "-i", sourcePath,
                "-frames:v", "1",
                "-vf", "scale='min(640,iw)':-2",
                "-y", outputPath
            };

            var duration = metadata.DurationSeconds.GetValueOrDefault();
            logger.LogInformation("Starting FFmpeg thumbnail generation for job {JobId}.", jobId);
            await RunProgressProcessAsync(
                options.Value.FfmpegPath,
                arguments,
                async line =>
                {
                    if (line.StartsWith("out_time_us=", StringComparison.Ordinal)
                        && long.TryParse(line.AsSpan("out_time_us=".Length), out var elapsedMicroseconds)
                        && duration > 0)
                    {
                        var progress = (int)Math.Clamp(
                            Math.Floor(elapsedMicroseconds / (duration * 10_000d)),
                            0,
                            99);
                        await reportProgressAsync(progress, cancellationToken);
                    }
                },
                cancellationToken);

            var outputInfo = new FileInfo(outputPath);
            if (!outputInfo.Exists || outputInfo.Length == 0)
            {
                throw new InvalidOperationException("FFmpeg completed without producing a thumbnail.");
            }

            return new VideoProcessingResult(
                "Thumbnail",
                storage.GetRelativePath(outputPath),
                JsonSerializer.Serialize(new { format = "jpeg" }),
                null,
                outputPath);
        }
        catch
        {
            await storage.DeleteAsync(outputPath);
            throw;
        }
    }

    private async Task<VideoMetadata> ProbeAsync(
        string sourcePath,
        long sourceFileSize,
        CancellationToken cancellationToken)
    {
        var arguments = new[]
        {
            "-v", "error",
            "-show_entries",
            "format=duration,size,format_name:stream=codec_type,codec_name,width,height,avg_frame_rate",
            "-of", "json",
            "-i", sourcePath
        };
        var rawJson = await RunCaptureProcessAsync(
            options.Value.FfprobePath,
            arguments,
            cancellationToken);

        using var document = JsonDocument.Parse(rawJson);
        var format = document.RootElement.TryGetProperty("format", out var formatElement)
            ? formatElement
            : default;
        var streams = document.RootElement.TryGetProperty("streams", out var streamsElement)
            && streamsElement.ValueKind == JsonValueKind.Array
                ? streamsElement.EnumerateArray().ToArray()
                : [];
        var videoStream = streams.FirstOrDefault(stream =>
            GetString(stream, "codec_type") == "video");
        var audioStream = streams.FirstOrDefault(stream =>
            GetString(stream, "codec_type") == "audio");
        var duration = ParseDouble(GetString(format, "duration"));
        var fileSize = long.TryParse(GetString(format, "size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedSize)
            ? parsedSize
            : sourceFileSize;

        var metadata = new VideoMetadata(
            duration,
            ParseInt(videoStream, "width"),
            ParseInt(videoStream, "height"),
            GetString(videoStream, "avg_frame_rate"),
            GetString(format, "format_name"),
            GetString(videoStream, "codec_name"),
            GetString(audioStream, "codec_name"),
            fileSize);

        if (metadata.DurationSeconds is null || metadata.DurationSeconds < 0
            || metadata.Width is null or <= 0
            || metadata.Height is null or <= 0
            || string.IsNullOrWhiteSpace(metadata.VideoCodec))
        {
            throw new InvalidDataException("FFprobe did not find a valid video stream and duration.");
        }

        return metadata;
    }

    private async Task RunVersionCheckAsync(
        string executable,
        string toolName,
        CancellationToken cancellationToken)
    {
        var output = await RunCaptureProcessAsync(executable, ["-version"], cancellationToken);
        if (!output.StartsWith(toolName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Configured {toolName} executable '{executable}' did not report a valid version.");
        }

        logger.LogInformation("{ToolName} available: {VersionLine}", toolName, output.Split('\n')[0].Trim());
    }

    private async Task<string> RunCaptureProcessAsync(
        string executable,
        IReadOnlyCollection<string> arguments,
        CancellationToken cancellationToken)
    {
        using var process = StartProcess(executable, arguments);
        using var timeoutSource = new CancellationTokenSource(GetProcessingTimeout());
        using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            timeoutSource.Token);
        try
        {
            var stdoutTask = process.StandardOutput.ReadToEndAsync(linkedSource.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(linkedSource.Token);
            await process.WaitForExitAsync(linkedSource.Token);
            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            EnsureSuccess(process, stderr, executable);
            return stdout;
        }
        catch (OperationCanceledException) when (
            timeoutSource.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            throw CreateTimeoutException();
        }
        catch
        {
            TryKill(process);
            throw;
        }
    }

    private async Task RunProgressProcessAsync(
        string executable,
        IReadOnlyCollection<string> arguments,
        Func<string, Task> processOutputLineAsync,
        CancellationToken cancellationToken)
    {
        using var process = StartProcess(executable, arguments);
        using var timeoutSource = new CancellationTokenSource(GetProcessingTimeout());
        using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            timeoutSource.Token);
        try
        {
            var stderrTask = process.StandardError.ReadToEndAsync(linkedSource.Token);
            while (await process.StandardOutput.ReadLineAsync(linkedSource.Token) is { } line)
            {
                await processOutputLineAsync(line);
            }

            await process.WaitForExitAsync(linkedSource.Token);
            var stderr = await stderrTask;
            EnsureSuccess(process, stderr, executable);
        }
        catch (OperationCanceledException) when (
            timeoutSource.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            throw CreateTimeoutException();
        }
        catch
        {
            TryKill(process);
            throw;
        }
    }

    private Process StartProcess(string executable, IReadOnlyCollection<string> arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException($"Could not start media tool '{executable}'.");
            }

            return process;
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    private TimeSpan GetProcessingTimeout() =>
        TimeSpan.FromSeconds(Math.Clamp(options.Value.ProcessingTimeoutSeconds, 10, 86_400));

    private TimeoutException CreateTimeoutException() =>
        new($"Media tool exceeded the {options.Value.ProcessingTimeoutSeconds}-second timeout.");

    private static void EnsureSuccess(Process process, string stderr, string executable)
    {
        if (process.ExitCode != 0)
        {
            var detail = stderr.Trim();
            if (detail.Length > 2_000)
            {
                detail = detail[^2_000..];
            }

            throw new InvalidOperationException(
                $"Media tool '{executable}' exited with code {process.ExitCode}: {detail}");
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static string? GetString(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(propertyName, out var value)
        && value.ValueKind != JsonValueKind.Null
            ? value.ToString()
            : null;

    private static int? ParseInt(JsonElement element, string propertyName) =>
        int.TryParse(GetString(element, propertyName), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    private static double? ParseDouble(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result)
            ? result
            : null;
}
