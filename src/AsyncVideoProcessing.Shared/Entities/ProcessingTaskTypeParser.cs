namespace AsyncVideoProcessing.Shared.Entities;

public static class ProcessingTaskTypeParser
{
    public static bool TryParse(string? value, out ProcessingTaskType taskType) =>
        Enum.TryParse(value, ignoreCase: true, out taskType) && Enum.IsDefined(taskType);
}
