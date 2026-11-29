namespace TimeKeeper.Core;

// F2/F5. Décide la phase (within budget / warning / enforce) selon :
// - le temps consommé en secondes
// - le DailyLimit et le WarningThreshold d'une Rule
// - le DaysMask (la règle s'applique-t-elle aujourd'hui ?)
public sealed class PolicyEvaluator
{
    public PolicyPhase EvaluatePhase(int consumedSeconds, Rule rule)
    {
        var limitSeconds = rule.DailyLimitMinutes * 60;
        var remaining = limitSeconds - consumedSeconds;

        if (remaining <= 0) return PolicyPhase.Enforce;
        if (remaining <= rule.WarningThresholdSeconds) return PolicyPhase.Warning;
        return PolicyPhase.WithinBudget;
    }

    public bool AppliesToday(Rule rule, DateTimeOffset utcNow)
    {
        var dayIndex = (int)utcNow.UtcDateTime.DayOfWeek; // Sunday = 0
        if (rule.DaysMask.Length != 7) return true;        // mask invalide = pas de filtre
        return rule.DaysMask[dayIndex] == '1';
    }

    public bool WithinSessionLimit(int sessionSeconds, Rule rule)
    {
        if (rule.SessionLimitMinutes <= 0) return true;
        return sessionSeconds < rule.SessionLimitMinutes * 60;
    }
}
