using TimeKeeper.Core;

namespace TimeKeeper.Core.Tests;

public sealed class BudgetCalculatorTests
{
    private sealed class FakeClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);
        public long MonotonicTicks { get; set; } = 1000;
        public int MonotonicTicksPerSecond => 1000;
        public TimeZoneInfo LocalTimeZone { get; set; } = TimeZoneInfo.Utc;
    }

    [Fact]
    public void Sum_ReturnsZero_WhenEmpty()
    {
        var sut = new BudgetCalculator(new FakeClock());
        Assert.Equal(0, sut.SumCountedMinutes(Array.Empty<ForegroundSample>()));
    }

    [Fact]
    public void Sum_AggregatesSecondsToMinutes()
    {
        var sut = new BudgetCalculator(new FakeClock());
        var samples = new[]
        {
            new ForegroundSample("sid", "chrome.exe", DateTimeOffset.UtcNow, 180),
            new ForegroundSample("sid", "chrome.exe", DateTimeOffset.UtcNow.AddMinutes(10), 300),
        };
        Assert.Equal(8, sut.SumCountedMinutes(samples));
    }

    [Fact]
    public void Remaining_ZeroWhenOverLimit()
    {
        var sut = new BudgetCalculator(new FakeClock());
        Assert.Equal(0, sut.ComputeRemainingSeconds(limitMinutes: 10, consumedSeconds: 1000));
    }

    [Fact]
    public void Remaining_Correct_WhenUnder()
    {
        var sut = new BudgetCalculator(new FakeClock());
        Assert.Equal(300, sut.ComputeRemainingSeconds(limitMinutes: 10, consumedSeconds: 300));
    }
}
