namespace TimeKeeper.Core;

// F2/F5. Decide la phase (within budget / warning / enforce) selon :
// - temps consomme dans la journee vs limite du jour-de-la-semaine
// - temps consomme dans la tranche horaire active vs quota de la tranche
//
// Sémantique des limites (issue #9):
//   -1 ou négatif -> illimité / pas de limite configurée
//    0            -> aucun écran autorisé (Enforce immédiat)
//    > 0          -> N minutes autorisées
public sealed class PolicyEvaluator
{
    public const int Unlimited = -1;

    public PolicyPhase EvaluatePhase(
        int dayConsumedSeconds,
        int dailyLimitMinutes,
        int slotConsumedSeconds,
        int slotLimitMinutes,
        int warningThresholdSeconds)
    {
        var dayConfigured = dailyLimitMinutes >= 0;
        var slotConfigured = slotLimitMinutes >= 0;
        if (!dayConfigured && !slotConfigured) return PolicyPhase.WithinBudget;

        // 0 = journée fermée. Quota épuisé avant même d'être commencé.
        if (dailyLimitMinutes == 0 || slotLimitMinutes == 0) return PolicyPhase.Enforce;

        var dayRemaining = dayConfigured ? dailyLimitMinutes * 60 - dayConsumedSeconds : int.MaxValue;
        var slotRemaining = slotConfigured ? slotLimitMinutes * 60 - slotConsumedSeconds : int.MaxValue;
        var effectiveRemaining = Math.Min(dayRemaining, slotRemaining);

        if (effectiveRemaining <= 0) return PolicyPhase.Enforce;
        if (effectiveRemaining <= warningThresholdSeconds) return PolicyPhase.Warning;
        return PolicyPhase.WithinBudget;
    }

    public int EffectiveRemainingSeconds(
        int dayConsumedSeconds, int dailyLimitMinutes,
        int slotConsumedSeconds, int slotLimitMinutes)
    {
        if (dailyLimitMinutes == 0 || slotLimitMinutes == 0) return 0;
        var dayRemaining = dailyLimitMinutes > 0 ? dailyLimitMinutes * 60 - dayConsumedSeconds : int.MaxValue;
        var slotRemaining = slotLimitMinutes > 0 ? slotLimitMinutes * 60 - slotConsumedSeconds : int.MaxValue;
        return Math.Max(0, Math.Min(dayRemaining, slotRemaining));
    }
}
