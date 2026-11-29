namespace TimeKeeper.Core;

// F2/F3/F5. Facade qui compose BudgetCalculator + PolicyEvaluator + catégorisation.
// Sans IO : elle reçoit les samples et la Rule en entrée et rend un verdict.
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
        int sessionSeconds)
    {
        if (!_policy.AppliesToday(rule, _clock.UtcNow))
        {
            return new RuleVerdict(PolicyPhase.WithinBudget, 0, 0, SessionViolation: false);
        }

        var counted = FilterCounted(samples, categories, rule.UserSid);
        var consumedSeconds = counted.Sum(s => (long)s.DurationSeconds);
        var phase = _policy.EvaluatePhase((int)consumedSeconds, rule);
        var remaining = _budget.ComputeRemainingSeconds(rule.DailyLimitMinutes, (int)consumedSeconds);
        var sessionViolation = !_policy.WithinSessionLimit(sessionSeconds, rule);

        return new RuleVerdict(phase, (int)consumedSeconds, remaining, sessionViolation);
    }

    public static IEnumerable<ForegroundSample> FilterCounted(
        IEnumerable<ForegroundSample> samples,
        IEnumerable<AppCategory> categories,
        string userSid)
    {
        var lookup = categories
            .Where(c => string.Equals(c.UserSid, userSid, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(c => c.ExecutableName, c => c.Counted, StringComparer.OrdinalIgnoreCase);

        foreach (var sample in samples)
        {
            if (!string.Equals(sample.UserSid, userSid, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Default = compté (apps non listées comptent, parent peut les exclure)
            var counted = !lookup.TryGetValue(sample.ExecutableName, out var flag) || flag;
            if (counted) yield return sample;
        }
    }
}

public sealed record RuleVerdict(
    PolicyPhase Phase,
    int ConsumedSeconds,
    int RemainingSeconds,
    bool SessionViolation);
