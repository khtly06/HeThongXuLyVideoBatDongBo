namespace MediaWorker.Processing;

public static class RetryDelayPolicy
{
    public static TimeSpan GetDelay(int attemptCount, int baseDelaySeconds, int maxDelaySeconds)
    {
        var baseDelay = Math.Clamp(baseDelaySeconds, 1, 3_600);
        var maxDelay = Math.Clamp(maxDelaySeconds, baseDelay, 3_600);
        var exponent = Math.Clamp(attemptCount - 1, 0, 20);
        return TimeSpan.FromSeconds(Math.Min(baseDelay * Math.Pow(2, exponent), maxDelay));
    }
}
