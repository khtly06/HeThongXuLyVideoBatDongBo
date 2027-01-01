using MediaWorker.Processing;

namespace MediaSystem.UnitTests;

public sealed class RetryDelayPolicyTests
{
    [Theory]
    [InlineData(1, 2, 60, 2)]
    [InlineData(2, 2, 60, 4)]
    [InlineData(3, 2, 5, 5)]
    [InlineData(1, 0, 60, 1)]
    [InlineData(1, 10, 3, 10)]
    public void GetDelay_applies_exponential_backoff_and_bounds(
        int attempt,
        int baseSeconds,
        int maximumSeconds,
        int expectedSeconds)
    {
        var delay = RetryDelayPolicy.GetDelay(attempt, baseSeconds, maximumSeconds);

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), delay);
    }
}
