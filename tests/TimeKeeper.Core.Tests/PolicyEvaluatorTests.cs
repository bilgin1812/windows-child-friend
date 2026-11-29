using TimeKeeper.Core;

namespace TimeKeeper.Core.Tests;

public sealed class PolicyEvaluatorTests
{
    private readonly PolicyEvaluator _sut = new();

    [Fact]
    public void WithinBudget_WhenBothLimitsFarFromReached()
    {
        var phase = _sut.EvaluatePhase(
            dayConsumedSeconds: 1000, dailyLimitMinutes: 60,
            slotConsumedSeconds: 500, slotLimitMinutes: 30,
            warningThresholdSeconds: 300);
        Assert.Equal(PolicyPhase.WithinBudget, phase);
    }

    [Fact]
    public void Warning_WhenDailyCloseToLimit()
    {
        // 60 min daily = 3600 s, consumed 3400 s, remaining 200 s < 300 s warning
        var phase = _sut.EvaluatePhase(
            dayConsumedSeconds: 3400, dailyLimitMinutes: 60,
            slotConsumedSeconds: 0, slotLimitMinutes: 60,
            warningThresholdSeconds: 300);
        Assert.Equal(PolicyPhase.Warning, phase);
    }

    [Fact]
    public void Warning_WhenSlotCloseToLimit()
    {
        var phase = _sut.EvaluatePhase(
            dayConsumedSeconds: 500, dailyLimitMinutes: 120,
            slotConsumedSeconds: 3400, slotLimitMinutes: 60,
            warningThresholdSeconds: 300);
        Assert.Equal(PolicyPhase.Warning, phase);
    }

    [Fact]
    public void Enforce_WhenDailyLimitReached()
    {
        var phase = _sut.EvaluatePhase(
            dayConsumedSeconds: 3600, dailyLimitMinutes: 60,
            slotConsumedSeconds: 0, slotLimitMinutes: 60,
            warningThresholdSeconds: 300);
        Assert.Equal(PolicyPhase.Enforce, phase);
    }

    [Fact]
    public void Enforce_WhenSlotLimitReached()
    {
        var phase = _sut.EvaluatePhase(
            dayConsumedSeconds: 500, dailyLimitMinutes: 120,
            slotConsumedSeconds: 3600, slotLimitMinutes: 60,
            warningThresholdSeconds: 300);
        Assert.Equal(PolicyPhase.Enforce, phase);
    }

    [Fact]
    public void Enforce_WhenDailyLimitIsZero()
    {
        // Issue #9: 0 min = "aucun écran autorisé aujourd'hui", pas "illimité".
        var phase = _sut.EvaluatePhase(
            dayConsumedSeconds: 0, dailyLimitMinutes: 0,
            slotConsumedSeconds: 0, slotLimitMinutes: PolicyEvaluator.Unlimited,
            warningThresholdSeconds: 300);
        Assert.Equal(PolicyPhase.Enforce, phase);
    }

    [Fact]
    public void Enforce_WhenSlotLimitIsZero()
    {
        var phase = _sut.EvaluatePhase(
            dayConsumedSeconds: 0, dailyLimitMinutes: PolicyEvaluator.Unlimited,
            slotConsumedSeconds: 0, slotLimitMinutes: 0,
            warningThresholdSeconds: 300);
        Assert.Equal(PolicyPhase.Enforce, phase);
    }

    [Fact]
    public void WithinBudget_WhenBothLimitsUnlimited()
    {
        // -1 = pas de limite configurée.
        var phase = _sut.EvaluatePhase(
            dayConsumedSeconds: 9999, dailyLimitMinutes: PolicyEvaluator.Unlimited,
            slotConsumedSeconds: 9999, slotLimitMinutes: PolicyEvaluator.Unlimited,
            warningThresholdSeconds: 300);
        Assert.Equal(PolicyPhase.WithinBudget, phase);
    }

    [Fact]
    public void EffectiveRemaining_IsMinimumOfTheTwo()
    {
        var remaining = _sut.EffectiveRemainingSeconds(
            dayConsumedSeconds: 1000, dailyLimitMinutes: 60,
            slotConsumedSeconds: 500, slotLimitMinutes: 30);
        Assert.Equal(1300, remaining);
    }

    [Fact]
    public void EffectiveRemaining_NeverNegative()
    {
        var remaining = _sut.EffectiveRemainingSeconds(
            dayConsumedSeconds: 9999, dailyLimitMinutes: 60,
            slotConsumedSeconds: 9999, slotLimitMinutes: 30);
        Assert.Equal(0, remaining);
    }
}
