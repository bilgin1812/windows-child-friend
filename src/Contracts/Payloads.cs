namespace Contracts;

// Payloads sérialisés dans IpcEnvelope.Payload. Un record par verbe (ou famille).
// camelCase à la sérialisation via JsonSerializerOptions.Web côté hôte.

// --- ParentConfig -> Service : PIN ---
public sealed record SetInitialPinPayload(string Pin);
public sealed record CheckPinPayload(string Pin);
public sealed record ChangePinPayload(string OldPin, string NewPin);

// CheckPin OK -> renvoie un token de session parent (sliding TTL).
// Le client stocke le token et l'envoie dans IpcEnvelope.AuthToken pour chaque
// commande ParentOnly. Les admins Windows passent sans token.
public sealed record CheckPinResult(string AuthToken, DateTime ExpiresAtUtc);

// Open: permet au LoginWindow de détecter firstRun sans exposer GetConfig.
public sealed record AuthStateResult(bool PinConfigured);

// --- ParentConfig -> Service : enfants ---
public sealed record AddChildPayload(string UserSid, string DisplayName);

// --- ParentConfig -> Service : règles ---
// DailyLimitsPerDay : 7 entrees, index 0 = Dimanche ... 6 = Samedi
// TimeSlots : plafonds separes par tranche horaire (0..24), ordonnes, disjoints.
public sealed record TimeSlotRecord(int StartHour, int EndHour, int MaxMinutes);
public sealed record RuleRecord(
    string? RuleId,
    string UserSid,
    string Name,
    int WarningThresholdSeconds,
    IReadOnlyList<int> DailyLimitsPerDay,
    IReadOnlyList<TimeSlotRecord> TimeSlots,
    EndActionType EndAction);
public sealed record UpsertRulePayload(RuleRecord Rule);
public sealed record DeleteRulePayload(string RuleId);

// --- ParentConfig -> Service : catégorisation apps ---
public sealed record AppCategoryRecord(string UserSid, string ExecutableName, bool Counted);
public sealed record UpsertAppCategoryPayload(AppCategoryRecord Category);

// --- ParentConfig -> Service : queries ---
public enum SummaryPeriod { Today, Week }
public sealed record GetSummaryPayload(string? UserSid, SummaryPeriod Period);
public sealed record SummaryAppRow(string ExecutableName, int MinutesConsumed, bool Counted);
public sealed record SummaryChild(string UserSid, string DisplayName, int MinutesConsumed, int MinutesLimit, IReadOnlyList<SummaryAppRow> Apps);
public sealed record SummaryResult(DateTime GeneratedAtUtc, IReadOnlyList<SummaryChild> Children);

public sealed record GetActiveSessionsPayload();
public sealed record ActiveSessionRecord(int SessionId, string UserSid, string DisplayName, bool IsOnline, int MinutesInSession);
public sealed record GetActiveSessionsResult(IReadOnlyList<ActiveSessionRecord> Sessions);

public sealed record GetForegroundHistoryPayload(string UserSid, DateTime FromUtc, DateTime ToUtc);
public sealed record ForegroundHistoryRow(DateTime StartedAtUtc, string ExecutableName, int DurationSeconds);
public sealed record GetForegroundHistoryResult(IReadOnlyList<ForegroundHistoryRow> Rows);

// --- Historique semaine ---
public sealed record GetWeekSummaryPayload(string? UserSid);
public sealed record WeekDayRow(DateTime Date, int MinutesConsumed, int MinutesLimit);
public sealed record WeekChildSummary(string UserSid, string DisplayName, IReadOnlyList<WeekDayRow> Days);
public sealed record WeekSummaryResult(IReadOnlyList<WeekChildSummary> Children);

// --- Bonus temps ---
public sealed record GrantBonusPayload(string UserSid, int Minutes, string? Reason);

// --- Mode devoirs ---
public sealed record SetHomeworkModePayload(string UserSid, int DurationMinutes);
public sealed record HomeworkModeStatus(string UserSid, bool Active, DateTime? EndsAtUtc);

public sealed record GetConfigPayload();
public sealed record ConfigResult(
    IReadOnlyList<RuleRecord> Rules,
    IReadOnlyList<AppCategoryRecord> AppCategories,
    IReadOnlyList<ChildRecord> Children,
    bool PinConfigured);
public sealed record ChildRecord(string UserSid, string DisplayName);

// --- UserAgent -> Service : events ---
public sealed record ForegroundEventPayload(
    string ExecutableName,
    DateTime StartedAtUtc,    // calculé agent-side (AD-5 point conversion unique)
    int DurationSeconds);
public sealed record PingPayload(long MonotonicTicks);
public sealed record PingResult(IReadOnlyList<PendingActionRecord> PendingActions);
public sealed record PendingActionRecord(string Kind, EndActionType Type, int Seconds, string Reason);
public sealed record SessionStartedPayload(DateTime StartedAtUtc);
public sealed record SessionEndedPayload(DateTime EndedAtUtc);

// --- ParentConfig -> Service : couper maintenant ---
public sealed record ForcePausePayload(string UserSid, string Reason);

// --- Service -> UserAgent : enforcement ---
public enum EndActionType { CloseApps, LockScreen, Overlay, FunMessage }
public sealed record ActionWarningPayload(EndActionType Type, int RemainingSeconds);
public sealed record ActionEnforcePayload(EndActionType Type, int GraceSeconds, string Reason);
public sealed record ActionAckPayload(EndActionType Type, bool Executed, string? Error);

// --- Système ---
public sealed record GetHealthResult(string Version, DateTime StartedAtUtc, int ActiveSessionsCount);
