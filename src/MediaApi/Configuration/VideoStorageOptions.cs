namespace MediaApi.Configuration;

public sealed class VideoStorageOptions
{
    public string RootPath { get; set; } = "../../storage";
    public long MaxUploadSizeBytes { get; set; } = 500_000_000;
}
