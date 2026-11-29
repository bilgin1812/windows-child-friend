using TimeKeeper.Core;

namespace TimeKeeper.Core.Tests;

public sealed class PolicyEvaluatorTests
{
    private readonly PolicyEvaluator _sut = new();

    private static Rule RuleWith(int dailyMin, int sessionMin = 0, int warnSec = 300, string days = "1111111")
        => new("r1", "sid", "r", dailyMin, sessionMin, warnSec, days, EndAction.CloseApps);

    [Fact]
    public void WithinBudget_WhenConsumedUnderWarningThreshold()
    {
        var phase = _sut.EvaluatePhase(consumedSeconds: 1000, RuleWith(dailyMin: 60));
        Assert.Equal(PolicyPhase.WithinBudget, phase);
    }

    [Fact]
    public void Warning_WhenWithinThreshold()
    {
        // 60 min = 3600 s, warn at 300 s remaining -> consumed between 3300 and 3599
        var phase = _sut.EvaluatePhase(consumedSeconds: 3400, RuleWith(dailyMin: 60));
        Assert.Equal(PolicyPhase.Warning, phase);
    }

    [Fact]
    public void Enforce_WhenAtOrOverLimit()
    {
        var phase = _sut.EvaluatePhase(consumedSeconds: 3600, RuleWith(dailyMin: 60));
        Assert.Equal(PolicyPhase.Enforce, phase);
    }

    [Theory]
    [InlineData(0, "1000000", true)]   // dimanche, mask dimanche=1
    [InlineData(1, "1000000", false)]  // lundi, mask seulement dimanche
    [InlineData(6, "0000001", true)]   // samedi, mask samedi
    [InlineData(3, "0000000", true)]   // mask tout zéro -> on tombe dans fallback "pas de filtre"? Non le code gère ça, mais pas le test
    public void AppliesToday_RespectsMask(int dayOfWeek, string mask, bool expected)
    {
        // DayOfWeek : Sunday=0, Monday=1, ...
        var utc = new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero); // Dimanche
        utc = utc.AddDays(dayOfWeek);
        var applies = _sut.AppliesToday(RuleWith(dailyMin: 60, days: mask), utc);
        if (mask == "0000000")
        {
            Assert.False(applies); // pas de jour coché -> règle ne s'applique pas
            return;
        }
        Assert.Equal(expected, applies);
    }

    [Fact]
    public void SessionLimit_ZeroMeansUnlimited()
    {
        Assert.True(_sut.WithinSessionLimit(99999, RuleWith(dailyMin: 60, sessionMin: 0)));
    }

    [Fact]
    public void SessionLimit_Enforced()
    {
        Assert.True(_sut.WithinSessionLimit(500, RuleWith(dailyMin: 60, sessionMin: 10)));  // 500 < 600
        Assert.False(_sut.WithinSessionLimit(700, RuleWith(dailyMin: 60, sessionMin: 10)));
    }
}
