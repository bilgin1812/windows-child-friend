namespace TimeKeeper.Core;

// Domaine pur. Pas de dépendance Windows/IO. Les records sont des miroirs des
// tables SQLite + des DTOs IPC — on les redéfinit ici pour isoler le domaine
// de Contracts (qui est l'interop wire).

public enum PolicyPhase { WithinBudget, Warning, Enforce }
public enum EndAction { CloseApps, LockScreen, Overlay, FunMessage }

public sealed record DailyBudget(string UserSid, DateOnly DateUtc, int ConsumedMinutes, int LimitMinutes, string? RuleId);

public sealed record TimeSlot(int StartHour, int EndHour, int MaxMinutes)
{
    public bool Contains(int hour) => StartHour <= hour && hour < EndHour;
    public bool IsValid() => StartHour >= 0 && EndHour <= 24 && StartHour < EndHour && MaxMinutes > 0;
}

// Type d'app pour la catégorisation. Seuls Game et Browser sont comptés dans
// le budget; Other est vu par le parent mais exclu. NotCounted est l'exclusion
// explicite (équivalente à Other pour la logique de comptage).
public enum AppTypeKind { NotCounted = 0, Game = 1, Browser = 2, Other = 3 }

public sealed record Rule(
    string RuleId,
    string UserSid,
    string Name,
    int WarningThresholdSeconds,
    IReadOnlyList<int> DailyLimitsPerDay,
    IReadOnlyList<TimeSlot> TimeSlots,
    EndAction EndAction,
    int FunMessageRepeats = 1)
{
    public int DailyLimitForToday(DateTimeOffset localNow)
    {
        var day = (int)localNow.DateTime.DayOfWeek;
        // Liste absente/malformée : on considère "pas de limite configurée"
        // (Unlimited), PAS "aucun écran" — sinon toute règle mal migrée ferme
        // la semaine (issue #9).
        if (DailyLimitsPerDay is null || DailyLimitsPerDay.Count != 7) return PolicyEvaluator.Unlimited;
        return DailyLimitsPerDay[day];
    }

    public TimeSlot? SlotForNow(DateTimeOffset localNow)
    {
        if (TimeSlots is null) return null;
        var hour = localNow.Hour;
        foreach (var s in TimeSlots) { if (s.Contains(hour)) return s; }
        return null;
    }
}

public sealed record AppCategory(string UserSid, string ExecutableName, AppTypeKind Type)
{
    // Vrai ssi l'app est comptée dans le budget. Game et Browser sont les seules
    // catégories comptées — Other et NotCounted sont exclues.
    public bool Counts => Type == AppTypeKind.Game || Type == AppTypeKind.Browser;
}

public sealed record ForegroundSample(
    string UserSid,
    string ExecutableName,
    DateTimeOffset StartedAtUtc,
    int DurationSeconds);
