namespace TimeKeeper.Core;

// Domaine pur. Pas de dépendance Windows/IO. Les records sont des miroirs des
// tables SQLite + des DTOs IPC — on les redéfinit ici pour isoler le domaine
// de Contracts (qui est l'interop wire).

public enum PolicyPhase { WithinBudget, Warning, Enforce }
public enum EndAction { CloseApps, LockScreen, Overlay }

public sealed record DailyBudget(string UserSid, DateOnly DateUtc, int ConsumedMinutes, int LimitMinutes, string? RuleId);

public sealed record Rule(
    string RuleId,
    string UserSid,
    string Name,
    int DailyLimitMinutes,
    int SessionLimitMinutes,
    int WarningThresholdSeconds,
    string DaysMask,    // 7 chars 0/1, dim...sam
    EndAction EndAction);

public sealed record AppCategory(string UserSid, string ExecutableName, bool Counted);

public sealed record ForegroundSample(
    string UserSid,
    string ExecutableName,
    DateTimeOffset StartedAtUtc,
    int DurationSeconds);
