using AsyncVideoProcessing.Shared.Entities;

namespace MediaSystem.UnitTests;

public sealed class ProcessingTaskTypeParserTests
{
    [Theory]
    [InlineData("Thumbnail", ProcessingTaskType.Thumbnail)]
    [InlineData("metadata", ProcessingTaskType.Metadata)]
    [InlineData("Transcode", ProcessingTaskType.Transcode)]
    public void TryParse_accepts_defined_task_types_case_insensitively(
        string value,
        ProcessingTaskType expected)
    {
        Assert.True(ProcessingTaskTypeParser.TryParse(value, out var actual));
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData("99")]
    public void TryParse_rejects_missing_or_undefined_task_types(string? value)
    {
        Assert.False(ProcessingTaskTypeParser.TryParse(value, out _));
    }
}
