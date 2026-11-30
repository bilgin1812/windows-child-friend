using TimeKeeper.Core;

namespace TimeKeeper.Core.Tests;

public sealed class RuleEngineTests
{
    private sealed class FakeClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);
        public long MonotonicTicks { get; set; } = 1000;
        public int MonotonicTicksPerSecond => 1000;
        public TimeZoneInfo LocalTimeZone { get; set; } = TimeZoneInfo.Utc;
    }

    private readonly FakeClock _clock = new();
    private readonly RuleEngine _sut;

    public RuleEngineTests()
    {
        _sut = new RuleEngine(new BudgetCalculator(_clock), new PolicyEvaluator(), _clock);
    }

    private static Rule MakeRule(
        int[]? dailyLimitsPerDay = null,
        TimeSlot[]? slots = null,
        EndAction act = EndAction.CloseApps,
        int warningSec = 300)
    {
        return new Rule(
            "r1", "sid", "test-rule",
            warningSec,
            dailyLimitsPerDay ?? new[] { 60, 60, 60, 60, 60, 60, 60 },
            slots ?? Array.Empty<TimeSlot>(),
            act);
    }

    // Partie C: Browser/Game comptent, Other/NotCounted sortent du budget,
    // non catégorisé = exclu (défaut sécurisé).
    private static AppCategory Browser(string exe) => new("sid", exe, AppTypeKind.Browser);
    private static AppCategory Game(string exe) => new("sid", exe, AppTypeKind.Game);
    private static AppCategory NotCounted(string exe) => new("sid", exe, AppTypeKind.NotCounted);
    private static AppCategory Other(string exe) => new("sid", exe, AppTypeKind.Other);

    [Fact]
    public void FilterCounted_ExcludesNotCountedAndOther()
    {
        var samples = new[]
        {
            new ForegroundSample("sid", "chrome.exe", _clock.UtcNow, 600),
            new ForegroundSample("sid", "word.exe",   _clock.UtcNow, 900),
            new ForegroundSample("sid", "vscode.exe", _clock.UtcNow, 300),
        };
        var categories = new[] { Browser("chrome.exe"), NotCounted("word.exe"), Other("vscode.exe") };
        var counted = RuleEngine.FilterCounted(samples, categories, "sid").ToList();
        Assert.Single(counted);
        Assert.Equal("chrome.exe", counted[0].ExecutableName);
    }

    [Fact]
    public void FilterCounted_UnknownAppIsExcludedByDefault()
    {
        // Partie C: défaut sécurisé — un exe jamais classé par le parent
        // n'est pas comptabilisé (évite notepad.exe, vscode.exe, etc.).
        var samples = new[] { new ForegroundSample("sid", "newgame.exe", _clock.UtcNow, 120) };
        var counted = RuleEngine.FilterCounted(samples, Array.Empty<AppCategory>(), "sid").ToList();
        Assert.Empty(counted);
    }

    [Fact]
    public void FilterCounted_IncludesGameAndBrowser()
    {
        var samples = new[]
        {
            new ForegroundSample("sid", "fortnite.exe", _clock.UtcNow, 600),
            new ForegroundSample("sid", "edge.exe",     _clock.UtcNow, 300),
        };
        var categories = new[] { Game("fortnite.exe"), Browser("edge.exe") };
        var counted = RuleEngine.FilterCounted(samples, categories, "sid").ToList();
        Assert.Equal(2, counted.Count);
    }

    [Fact]
    public void Evaluate_WithinBudget_WhenUnderDailyLimit()
    {
        var samples = new[] { new ForegroundSample("sid", "chrome.exe", _clock.UtcNow, 600) };
        var rule = MakeRule();
        var v = _sut.Evaluate(samples, new[] { Browser("chrome.exe") }, rule);
        Assert.Equal(PolicyPhase.WithinBudget, v.Phase);
        Assert.Equal(600, v.DayConsumedSeconds);
    }

    [Fact]
    public void Evaluate_Enforce_WhenDailyLimitExceeded()
    {
        var samples = new[] { new ForegroundSample("sid", "chrome.exe", _clock.UtcNow, 3700) };
        var rule = MakeRule();
        var v = _sut.Evaluate(samples, new[] { Browser("chrome.exe") }, rule);
        Assert.Equal(PolicyPhase.Enforce, v.Phase);
    }

    [Fact]
    public void Evaluate_Enforce_WhenDayLimitIsZero()
    {
        // Issue #9: lundi=0 veut dire "aucun écran lundi", pas "illimité".
        var samples = new[] { new ForegroundSample("sid", "chrome.exe", _clock.UtcNow, 0) };
        var rule = MakeRule(dailyLimitsPerDay: new[] { 60, 0, 60, 60, 60, 60, 60 });
        var v = _sut.Evaluate(samples, new[] { Browser("chrome.exe") }, rule);
        Assert.Equal(PolicyPhase.Enforce, v.Phase);
    }

    [Fact]
    public void Evaluate_WithinBudget_WhenDayLimitIsUnlimited()
    {
        var samples = new[] { new ForegroundSample("sid", "chrome.exe", _clock.UtcNow, 9999) };
        var rule = MakeRule(dailyLimitsPerDay: new[] { 60, PolicyEvaluator.Unlimited, 60, 60, 60, 60, 60 });
        var v = _sut.Evaluate(samples, new[] { Browser("chrome.exe") }, rule);
        Assert.Equal(PolicyPhase.WithinBudget, v.Phase);
    }

    [Fact]
    public void TodayLocal_StraddlesMidnightCorrectly()
    {
        // Issue #6: à 22h30 UTC un dimanche, en UTC+2, c'est déjà lundi 00h30
        // local. Le jour budgétaire doit être lundi, pas dimanche.
        var utcPlus2 = TimeZoneInfo.CreateCustomTimeZone("test+2", TimeSpan.FromHours(2), "+2", "+2");
        var clock = new FakeClock
        {
            UtcNow = new DateTimeOffset(2026, 11, 29, 22, 30, 0, TimeSpan.Zero),  // Sunday 22h30 UTC
            LocalTimeZone = utcPlus2,
        };
        Assert.Equal(new DateOnly(2026, 11, 30), clock.TodayLocal());    // Monday locally
        Assert.Equal(DayOfWeek.Monday, clock.NowLocal().DayOfWeek);
    }

    [Fact]
    public void Evaluate_BonusOnZeroDay_OpensExactlyBonusMinutes()
    {
        // Jour fermé (0) + bonus 30 min: on peut consommer 30 min, pas plus.
        var rule = MakeRule(dailyLimitsPerDay: new[] { 60, 0, 60, 60, 60, 60, 60 });
        var cats = new[] { Browser("chrome.exe") };
        var samples = new[] { new ForegroundSample("sid", "chrome.exe", _clock.UtcNow, 10 * 60) };
        var v = _sut.Evaluate(samples, cats, rule, bonusMinutesForToday: 30);
        Assert.Equal(PolicyPhase.WithinBudget, v.Phase);
        Assert.Equal(30, v.DailyLimitMinutes);

        var over = new[] { new ForegroundSample("sid", "chrome.exe", _clock.UtcNow, 35 * 60) };
        var v2 = _sut.Evaluate(over, cats, rule, bonusMinutesForToday: 30);
        Assert.Equal(PolicyPhase.Enforce, v2.Phase);
    }

    [Fact]
    public void Rule_DailyLimitForToday_ReturnsCorrectDay()
    {
        var r = MakeRule(dailyLimitsPerDay: new[] { 10, 20, 30, 40, 50, 60, 70 });
        // 2026-11-30 = Lundi -> index 1 -> 20
        var limit = r.DailyLimitForToday(new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero));
        Assert.Equal(20, limit);
    }

    [Fact]
    public void Rule_SlotForNow_MatchesActiveHour()
    {
        var slots = new[] { new TimeSlot(7, 13, 60), new TimeSlot(13, 17, 60) };
        var r = MakeRule(slots: slots);
        var slot = r.SlotForNow(new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero));
        Assert.NotNull(slot);
        Assert.Equal(7, slot!.StartHour);
    }

    [Fact]
    public void Rule_SlotForNow_ReturnsNullOutsideAnySlot()
    {
        var slots = new[] { new TimeSlot(7, 13, 60) };
        var r = MakeRule(slots: slots);
        var slot = r.SlotForNow(new DateTimeOffset(2026, 11, 30, 18, 0, 0, TimeSpan.Zero));
        Assert.Null(slot);
    }
}
