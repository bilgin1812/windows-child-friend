namespace TimeKeeper.Core;

// F2/F5. Decide la phase (within budget / warning / enforce) selon :
// - temps consomme dans la journee vs limite du jour-de-la-semaine
// - temps consomme dans la tranche horaire active vs quota de la tranche
public sealed class PolicyEvaluator
{
    public PolicyPhase EvaluatePhase(
        int dayConsumedSeconds,
        int dailyLimitMinutes,
        int slotConsumedSeconds,
        int slotLimitMinutes,
        int warningThresholdSeconds)
    {
        if (dailyLimitMinutes <= 0 && slotLimitMinutes <= 0) return PolicyPhase.WithinBudget;

        var dayRemaining = int.MaxValue;
        if (dailyLimitMinutes > 0) dayRemaining = dailyLimitMinutes * 60 - dayConsumedSeconds;

        var slotRemaining = int.MaxValue;
        if (slotLimitMinutes > 0) slotRemaining = slotLimitMinutes * 60 - slotConsumedSeconds;

        var effectiveRemaining = Math.Min(dayRemaining, slotRemaining);

        if (effectiveRemaining <= 0) return PolicyPhase.Enforce;
        if (effectiveRemaining <= warningThresholdSeconds) return PolicyPhase.Warning;
        return PolicyPhase.WithinBudget;
    }

    public int EffectiveRemainingSeconds(
        int dayConsumedSeconds, int dailyLimitMinutes,
        int slotConsumedSeconds, int slotLimitMinutes)
    {
        var dayRemaining = dailyLimitMinutes > 0 ? dailyLimitMinutes * 60 - dayConsumedSeconds : int.MaxValue;
        var slotRemaining = slotLimitMinutes > 0 ? slotLimitMinutes * 60 - slotConsumedSeconds : int.MaxValue;
        return Math.Max(0, Math.Min(dayRemaining, slotRemaining));
    }
}
