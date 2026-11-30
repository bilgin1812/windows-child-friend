namespace TimeKeeper.Core;

// F2/F3/F5. Facade qui compose BudgetCalculator + PolicyEvaluator + categorisation.
// Sans IO : elle recoit les samples et la Rule en entree et rend un verdict.
public sealed class RuleEngine
{
    private readonly BudgetCalculator _budget;
    private readonly PolicyEvaluator _policy;
    private readonly IClock _clock;

    public RuleEngine(BudgetCalculator budget, PolicyEvaluator policy, IClock clock)
    {
        _budget = budget;
        _policy = policy;
        _clock = clock;
    }

    public RuleVerdict Evaluate(
        IReadOnlyCollection<ForegroundSample> samples,
        IReadOnlyCollection<AppCategory> categories,
        Rule rule,
        int bonusMinutesForToday = 0)
    {
        var localNow = _clock.UtcNow.ToLocalTime();
        var baseLimit = rule.DailyLimitForToday(localNow);
        // Sémantique (issue #9): -1 = illimité, 0 = Enforce, N>0 = N minutes.
        // Bonus s'applique uniquement si une limite positive existe. Un bonus sur
        // une journée fermée (0) rouvre exactement la durée du bonus.
        var dailyLimit = baseLimit switch
        {
            > 0 => baseLimit + Math.Max(0, bonusMinutesForToday),
            0 => Math.Max(0, bonusMinutesForToday),
            _ => baseLimit,  // négatif = illimité, le bonus n'a pas de sens
        };
        var slot = rule.SlotForNow(localNow);
        var slotLimit = slot?.MaxMinutes ?? PolicyEvaluator.Unlimited;

        if (dailyLimit < 0 && slot is null)
        {
            return new RuleVerdict(PolicyPhase.WithinBudget, 0, int.MaxValue, 0, dailyLimit, slotLimit, slot);
        }

        var countedToday = FilterCountedToday(samples, categories, rule.UserSid, localNow);
        var daySeconds = countedToday.Sum(s => (long)s.DurationSeconds);

        var slotSeconds = 0L;
        if (slot is not null)
        {
            var slotStart = new DateTimeOffset(localNow.Year, localNow.Month, localNow.Day, slot.StartHour, 0, 0, localNow.Offset);
            var slotEnd = slot.EndHour >= 24
                ? slotStart.AddDays(1)
                : new DateTimeOffset(localNow.Year, localNow.Month, localNow.Day, slot.EndHour, 0, 0, localNow.Offset);
            slotSeconds = countedToday
                .Where(s => IsWithinLocal(s.StartedAtUtc, slotStart, slotEnd))
                .Sum(s => (long)s.DurationSeconds);
        }
        _ = _budget;

        var phase = _policy.EvaluatePhase(
            (int)daySeconds, dailyLimit,
            (int)slotSeconds, slotLimit,
            rule.WarningThresholdSeconds);
        var remaining = _policy.EffectiveRemainingSeconds(
            (int)daySeconds, dailyLimit,
            (int)slotSeconds, slotLimit);

        return new RuleVerdict(phase, (int)daySeconds, remaining, (int)slotSeconds, dailyLimit, slotLimit, slot);
    }

    // Règle de comptage: seul Game ou Browser compte vers le budget.
    // Non catégorisé = NotCounted par défaut (pas d'effet sur le budget tant
    // que le parent n'a pas classé l'exe explicitement). Cf. plan Partie C.
    public static IEnumerable<ForegroundSample> FilterCounted(
        IEnumerable<ForegroundSample> samples,
        IEnumerable<AppCategory> categories,
        string userSid)
    {
        var lookup = categories
            .Where(c => string.Equals(c.UserSid, userSid, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(c => c.ExecutableName, c => c.Type, StringComparer.OrdinalIgnoreCase);

        foreach (var sample in samples)
        {
            if (!string.Equals(sample.UserSid, userSid, StringComparison.OrdinalIgnoreCase)) continue;
            if (!lookup.TryGetValue(sample.ExecutableName, out var type)) continue;
            if (type == AppTypeKind.Game || type == AppTypeKind.Browser) yield return sample;
        }
    }

    private static IReadOnlyList<ForegroundSample> FilterCountedToday(
        IEnumerable<ForegroundSample> samples,
        IEnumerable<AppCategory> categories,
        string userSid,
        DateTimeOffset localNow)
    {
        var dayStart = new DateTimeOffset(localNow.Year, localNow.Month, localNow.Day, 0, 0, 0, localNow.Offset);
        var dayEnd = dayStart.AddDays(1);
        return FilterCounted(samples, categories, userSid)
            .Where(s => IsWithinLocal(s.StartedAtUtc, dayStart, dayEnd))
            .ToList();
    }

    private static bool IsWithinLocal(DateTimeOffset startedAtUtc, DateTimeOffset lowLocal, DateTimeOffset highLocal)
    {
        var localStart = startedAtUtc.ToLocalTime();
        return localStart >= lowLocal && localStart < highLocal;
    }
}

public sealed record RuleVerdict(
    PolicyPhase Phase,
    int DayConsumedSeconds,
    int RemainingSeconds,
    int SlotConsumedSeconds,
    int DailyLimitMinutes,
    int SlotLimitMinutes,
    TimeSlot? ActiveSlot);
