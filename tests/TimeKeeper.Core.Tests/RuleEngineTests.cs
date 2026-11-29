using TimeKeeper.Core;

namespace TimeKeeper.Core.Tests;

public sealed class RuleEngineTests
{
    private sealed class FakeClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);
        public long MonotonicTicks { get; set; } = 1000;
        public int MonotonicTicksPerSecond => 1000;
    }

    private readonly FakeClock _clock = new();
    private readonly RuleEngine _sut;

    public RuleEngineTests()
    {
        _sut = new RuleEngine(new BudgetCalculator(_clock), new PolicyEvaluator(), _clock);
    }

    private static Rule RuleWith(int dailyMin, EndAction act = EndAction.CloseApps, string days = "1111111")
        => new("r1", "sid", "r", dailyMin, 0, 300, days, act);

    [Fact]
    public void FilterCounted_ExcludesUncountedApps()
    {
        var samples = new[]
        {
            new ForegroundSample("sid", "chrome.exe", _clock.UtcNow, 600),
            new ForegroundSample("sid", "word.exe",  _clock.UtcNow, 900),
        };
        var categories = new[]
        {
            new AppCategory("sid", "word.exe", Counted: false),
        };
        var counted = RuleEngine.FilterCounted(samples, categories, "sid").ToList();
        Assert.Single(counted);
        Assert.Equal("chrome.exe", counted[0].ExecutableName);
    }

    [Fact]
    public void FilterCounted_UnknownAppIsCountedByDefault()
    {
        var samples = new[] { new ForegroundSample("sid", "newgame.exe", _clock.UtcNow, 120) };
        var counted = RuleEngine.FilterCounted(samples, Array.Empty<AppCategory>(), "sid").ToList();
        Assert.Single(counted);
    }

    [Fact]
    public void Evaluate_ReturnsWithinBudget_WhenUnderLimit()
    {
        var samples = new[] { new ForegroundSample("sid", "chrome.exe", _clock.UtcNow, 600) };
        var v = _sut.Evaluate(samples, Array.Empty<AppCategory>(), RuleWith(60), sessionSeconds: 100);
        Assert.Equal(PolicyPhase.WithinBudget, v.Phase);
        Assert.Equal(600, v.ConsumedSeconds);
    }

    [Fact]
    public void Evaluate_ReturnsEnforce_WhenOverLimit()
    {
        var samples = new[] { new ForegroundSample("sid", "chrome.exe", _clock.UtcNow, 3700) };
        var v = _sut.Evaluate(samples, Array.Empty<AppCategory>(), RuleWith(60), sessionSeconds: 100);
        Assert.Equal(PolicyPhase.Enforce, v.Phase);
    }

    [Fact]
    public void Evaluate_IgnoresRule_WhenDayOff()
    {
        var samples = new[] { new ForegroundSample("sid", "chrome.exe", _clock.UtcNow, 9999) };
        // 2026-11-29 = dimanche. Mask dimanche=0.
        var rule = RuleWith(60, days: "0111111");
        var v = _sut.Evaluate(samples, Array.Empty<AppCategory>(), rule, 100);
        Assert.Equal(PolicyPhase.WithinBudget, v.Phase);
    }

    [Fact]
    public void Evaluate_RespectsSessionLimit()
    {
        var samples = new[] { new ForegroundSample("sid", "chrome.exe", _clock.UtcNow, 200) };
        var rule = new Rule("r", "sid", "n", 120, 10, 300, "1111111", EndAction.CloseApps);
        var v = _sut.Evaluate(samples, Array.Empty<AppCategory>(), rule, sessionSeconds: 700);
        Assert.True(v.SessionViolation);
    }
}
