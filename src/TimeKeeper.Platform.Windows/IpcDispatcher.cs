using System.Text.Json;
using Contracts;
using Microsoft.Extensions.Logging;
using TimeKeeper.Core;

namespace TimeKeeper.Platform.Windows;

// AD-17. Dispatcher central qui mappe un Type IPC vers un handler C#.
// Toute valeur inconnue -> UnknownCommand.
public sealed class IpcDispatcher
{
    private readonly ILogger<IpcDispatcher> _logger;
    private readonly SqliteStore _store;
    private readonly PinRateLimiter _rateLimiter;
    private readonly IClock _clock;
    private readonly ActiveSessionsRegistry _sessions;
    private readonly ActionQueue _actions;
    private readonly Watchdog _watchdog;

    public IpcDispatcher(
        ILogger<IpcDispatcher> logger,
        SqliteStore store,
        PinRateLimiter rateLimiter,
        IClock clock,
        ActiveSessionsRegistry sessions,
        ActionQueue actions,
        Watchdog watchdog)
    {
        _logger = logger;
        _store = store;
        _rateLimiter = rateLimiter;
        _clock = clock;
        _sessions = sessions;
        _actions = actions;
        _watchdog = watchdog;
    }

    public Task<IpcResponse> DispatchAsync(string type, IpcSender sender, JsonElement? payload)
    {
        try
        {
            return type switch
            {
                IpcMessageTypes.Ping => Task.FromResult(HandlePing(sender)),
                IpcMessageTypes.SetInitialPin => Task.FromResult(HandleSetInitialPin(payload)),
                IpcMessageTypes.CheckPin => Task.FromResult(HandleCheckPin(payload)),
                IpcMessageTypes.ChangePin => Task.FromResult(HandleChangePin(payload)),
                IpcMessageTypes.UpsertRule => Task.FromResult(HandleUpsertRule(payload)),
                IpcMessageTypes.DeleteRule => Task.FromResult(HandleDeleteRule(payload)),
                IpcMessageTypes.UpsertAppCategory => Task.FromResult(HandleUpsertAppCategory(payload)),
                IpcMessageTypes.AddChild => Task.FromResult(HandleAddChild(payload)),
                IpcMessageTypes.GetConfig => Task.FromResult(HandleGetConfig()),
                IpcMessageTypes.GetSummary => Task.FromResult(HandleGetSummary(payload)),
                IpcMessageTypes.GetActiveSessions => Task.FromResult(HandleGetActiveSessions()),
                IpcMessageTypes.GetForegroundHistory => Task.FromResult(HandleGetForegroundHistory(payload)),
                IpcMessageTypes.ForegroundEvent => Task.FromResult(HandleForegroundEvent(sender, payload)),
                IpcMessageTypes.SessionStarted => Task.FromResult(HandleSessionStarted(sender)),
                IpcMessageTypes.SessionEnded => Task.FromResult(HandleSessionEnded(sender)),
                IpcMessageTypes.ActionAck => Task.FromResult(HandleActionAck(sender, payload)),
                IpcMessageTypes.ForcePause => Task.FromResult(HandleForcePause(payload)),
                IpcMessageTypes.GetHealth => Task.FromResult(HandleGetHealth()),
                _ => Task.FromResult(new IpcResponse(false, ResultCode.UnknownCommand, $"Unknown type: {type}", null)),
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Dispatch failed for type {Type}", type);
            return Task.FromResult(new IpcResponse(false, ResultCode.InternalError, ex.Message, null));
        }
    }

    private static IpcResponse Ok(object? payload) => new(true, ResultCode.Ok, null, payload);
    private static IpcResponse Err(ResultCode code, string msg) => new(false, code, msg, null);

    private T? Deserialize<T>(JsonElement? payload)
    {
        if (payload is null) return default;
        return JsonSerializer.Deserialize<T>(payload.Value.GetRawText(), IpcServer.Json);
    }

    // --- Ping (porte aussi les pending actions pour le UserAgent) ---

    private IpcResponse HandlePing(IpcSender sender)
    {
        _watchdog.NoteHeartbeat(sender.SessionId, _clock.UtcNow);
        var pending = _actions.DrainFor(sender.SessionId)
            .Select(p => new PendingActionRecord(p.IsWarning ? "warning" : "enforce", p.Type, p.Seconds, p.Reason))
            .ToList();
        return Ok(new PingResult(pending));
    }

    // --- PIN ---

    private IpcResponse HandleSetInitialPin(JsonElement? payload)
    {
        var dto = Deserialize<SetInitialPinPayload>(payload) ?? throw new ArgumentException("payload required");
        if (_store.GetPinHash() is not null) return Err(ResultCode.Unauthorized, "PIN already set");
        _store.SetPinHash(Pbkdf2Hasher.Hash(dto.Pin));
        _rateLimiter.NoteSuccess();
        return Ok(null);
    }

    private IpcResponse HandleCheckPin(JsonElement? payload)
    {
        var dto = Deserialize<CheckPinPayload>(payload) ?? throw new ArgumentException("payload required");
        if (_rateLimiter.IsLocked(_clock.UtcNow)) return Err(ResultCode.PinLockedOut, "PIN locked");
        var hash = _store.GetPinHash();
        if (hash is null) return Err(ResultCode.Unauthorized, "PIN not configured");
        if (Pbkdf2Hasher.Verify(dto.Pin, hash)) { _rateLimiter.NoteSuccess(); return Ok(null); }
        _rateLimiter.NoteFailure(_clock.UtcNow);
        return Err(ResultCode.PinInvalid, "Wrong PIN");
    }

    private IpcResponse HandleChangePin(JsonElement? payload)
    {
        var dto = Deserialize<ChangePinPayload>(payload) ?? throw new ArgumentException("payload required");
        var check = HandleCheckPin(new SerializedPayload(new CheckPinPayload(dto.OldPin)).ToElement());
        if (!check.Ok) return check;
        _store.SetPinHash(Pbkdf2Hasher.Hash(dto.NewPin));
        return Ok(null);
    }

    // --- Rules / Apps / Config ---

    private IpcResponse HandleUpsertRule(JsonElement? payload)
    {
        var dto = Deserialize<UpsertRulePayload>(payload) ?? throw new ArgumentException("payload required");
        var r = dto.Rule;
        var dailyLimits = r.DailyLimitsPerDay ?? new List<int>();
        if (dailyLimits.Count != 7)
        {
            var padded = new int[7];
            for (var i = 0; i < 7 && i < dailyLimits.Count; i++) padded[i] = dailyLimits[i];
            dailyLimits = padded;
        }
        var slots = (r.TimeSlots ?? new List<TimeSlotRecord>())
            .Select(s => new TimeSlot(s.StartHour, s.EndHour, s.MaxMinutes))
            .Where(s => s.IsValid())
            .ToList();
        var rule = new Rule(
            r.RuleId ?? string.Empty, r.UserSid, r.Name,
            r.WarningThresholdSeconds,
            dailyLimits.ToList(),
            slots,
            Enum.TryParse<EndAction>(r.EndAction.ToString(), out var act) ? act : EndAction.CloseApps);
        var ruleId = _store.UpsertRule(rule);
        return Ok(new { RuleId = ruleId });
    }

    private IpcResponse HandleDeleteRule(JsonElement? payload)
    {
        var dto = Deserialize<DeleteRulePayload>(payload) ?? throw new ArgumentException("payload required");
        _store.DeleteRule(dto.RuleId);
        return Ok(null);
    }

    private IpcResponse HandleUpsertAppCategory(JsonElement? payload)
    {
        var dto = Deserialize<UpsertAppCategoryPayload>(payload) ?? throw new ArgumentException("payload required");
        _store.UpsertAppCategory(new AppCategory(dto.Category.UserSid, dto.Category.ExecutableName, dto.Category.Counted));
        return Ok(null);
    }

    private IpcResponse HandleAddChild(JsonElement? payload)
    {
        var dto = Deserialize<AddChildPayload>(payload) ?? throw new ArgumentException("payload required");
        if (string.IsNullOrWhiteSpace(dto.UserSid) || string.IsNullOrWhiteSpace(dto.DisplayName))
        {
            return Err(ResultCode.InternalError, "UserSid et DisplayName sont obligatoires.");
        }
        _store.EnsureChild(dto.UserSid, dto.DisplayName);
        return Ok(null);
    }

    private IpcResponse HandleGetConfig()
    {
        var rules = _store.ListRules().Select(r => new RuleRecord(
            r.RuleId, r.UserSid, r.Name,
            r.WarningThresholdSeconds,
            r.DailyLimitsPerDay.ToList(),
            r.TimeSlots.Select(s => new TimeSlotRecord(s.StartHour, s.EndHour, s.MaxMinutes)).ToList(),
            Enum.TryParse<EndActionType>(r.EndAction.ToString(), out var t) ? t : EndActionType.CloseApps)).ToList();
        var apps = _store.ListAppCategories().Select(a => new AppCategoryRecord(a.UserSid, a.ExecutableName, a.Counted)).ToList();
        var kids = _store.ListChildren().Select(c => new ChildRecord(c.Sid, c.Name)).ToList();
        return Ok(new ConfigResult(rules, apps, kids, _store.GetPinHash() is not null));
    }

    // --- Summary & history ---

    private IpcResponse HandleGetSummary(JsonElement? payload)
    {
        var dto = Deserialize<GetSummaryPayload>(payload) ?? new GetSummaryPayload(null, SummaryPeriod.Today);
        var today = DateOnly.FromDateTime(_clock.UtcNow.UtcDateTime);
        var children = _store.ListChildren();
        var categories = _store.ListAppCategories();
        var rules = _store.ListRules();

        var rows = children
            .Where(c => dto.UserSid is null || string.Equals(c.Sid, dto.UserSid, StringComparison.OrdinalIgnoreCase))
            .Select(c =>
            {
                var samples = _store.GetForegroundEventsForDay(c.Sid, today);
                var counted = RuleEngine.FilterCounted(samples, categories, c.Sid).ToList();
                var totalSec = counted.Sum(s => (long)s.DurationSeconds);
                var rule = rules.FirstOrDefault(r => r.UserSid == c.Sid);
                var limit = rule?.DailyLimitForToday(_clock.UtcNow.ToLocalTime()) ?? 0;
                var appRows = samples
                    .GroupBy(s => s.ExecutableName)
                    .Select(g => new SummaryAppRow(
                        g.Key,
                        (int)(g.Sum(s => (long)s.DurationSeconds) / 60),
                        categories.FirstOrDefault(cat => cat.UserSid == c.Sid && cat.ExecutableName == g.Key)?.Counted ?? true))
                    .OrderByDescending(a => a.MinutesConsumed)
                    .ToList();
                return new SummaryChild(c.Sid, c.Name, (int)(totalSec / 60), limit, appRows);
            })
            .ToList();

        return Ok(new SummaryResult(_clock.UtcNow.UtcDateTime, rows));
    }

    private IpcResponse HandleGetActiveSessions()
    {
        var active = _sessions.Snapshot(_clock.UtcNow);
        var children = _store.ListChildren();
        var rows = active.Select(s => new ActiveSessionRecord(
            s.SessionId,
            s.UserSid,
            children.FirstOrDefault(c => string.Equals(c.Sid, s.UserSid, StringComparison.OrdinalIgnoreCase)).Name ?? s.UserSid,
            s.IsOnline,
            s.MinutesInSession)).ToList();
        return Ok(new GetActiveSessionsResult(rows));
    }

    private IpcResponse HandleGetForegroundHistory(JsonElement? payload)
    {
        var dto = Deserialize<GetForegroundHistoryPayload>(payload) ?? throw new ArgumentException("payload required");
        var day = DateOnly.FromDateTime(dto.FromUtc);
        var samples = _store.GetForegroundEventsForDay(dto.UserSid, day);
        var rows = samples.Select(s => new ForegroundHistoryRow(s.StartedAtUtc.UtcDateTime, s.ExecutableName, s.DurationSeconds)).ToList();
        return Ok(new GetForegroundHistoryResult(rows));
    }

    // --- Agent events ---

    private IpcResponse HandleForegroundEvent(IpcSender sender, JsonElement? payload)
    {
        var dto = Deserialize<ForegroundEventPayload>(payload) ?? throw new ArgumentException("payload required");
        _store.EnsureChild(sender.UserSid, sender.UserSid);
        _store.InsertForegroundEvent(sender.UserSid, dto.ExecutableName, dto.StartedAtUtc, dto.DurationSeconds);
        return Ok(null);
    }

    private IpcResponse HandleSessionStarted(IpcSender sender)
    {
        _sessions.MarkOnline(sender.SessionId, sender.UserSid, _clock.UtcNow);
        _store.EnsureChild(sender.UserSid, sender.UserSid);
        return Ok(null);
    }

    private IpcResponse HandleSessionEnded(IpcSender sender)
    {
        _sessions.MarkOffline(sender.SessionId);
        return Ok(null);
    }

    private IpcResponse HandleActionAck(IpcSender sender, JsonElement? payload)
    {
        var dto = Deserialize<ActionAckPayload>(payload) ?? throw new ArgumentException("payload required");
        _actions.NoteAck(sender.SessionId, dto.Type, dto.Executed);
        return Ok(null);
    }

    private IpcResponse HandleGetHealth()
        => Ok(new GetHealthResult("0.1.0", _clock.UtcNow.UtcDateTime, _sessions.OnlineCount));

    // Pause maintenant : emet une ACTION_ENFORCE immediate pour l'enfant,
    // en utilisant l'EndAction defini dans sa regle active.
    private IpcResponse HandleForcePause(JsonElement? payload)
    {
        var dto = Deserialize<ForcePausePayload>(payload) ?? throw new ArgumentException("payload required");
        if (string.IsNullOrWhiteSpace(dto.UserSid)) return Err(ResultCode.InternalError, "UserSid requis");

        var rule = _store.FindActiveRuleFor(dto.UserSid);
        var action = rule is null ? EndAction.LockScreen : rule.EndAction;
        var type = action switch
        {
            EndAction.LockScreen => EndActionType.LockScreen,
            EndAction.Overlay => EndActionType.Overlay,
            EndAction.FunMessage => EndActionType.FunMessage,
            _ => EndActionType.CloseApps,
        };
        var grace = type == EndActionType.CloseApps ? 10 : 0;
        var reason = string.IsNullOrWhiteSpace(dto.Reason) ? "Pause demandée par le parent" : dto.Reason;

        var sessionIds = _sessions.OnlineSessionIdsForSid(dto.UserSid).ToList();
        if (sessionIds.Count == 0)
        {
            _logger.LogWarning("ForcePause requested for {Sid} but no online session", dto.UserSid);
            return Err(ResultCode.UnknownSession, "Cet enfant n'est pas connecté en ce moment.");
        }
        foreach (var sid in sessionIds)
        {
            _actions.Enqueue(sid, dto.UserSid, type, grace, reason);
            _logger.LogInformation("ForcePause enqueued for session {Sid} user {User} action {Type}", sid, dto.UserSid, type);
        }
        return Ok(null);
    }

    // Helper pour re-serialiser/désérialiser un payload typé.
    private sealed class SerializedPayload
    {
        private readonly object _payload;
        public SerializedPayload(object payload) { _payload = payload; }
        public JsonElement ToElement()
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(_payload, IpcServer.Json);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }
    }
}
