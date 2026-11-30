using System.Text.Json;
using Contracts;
using Microsoft.Extensions.Logging;
using TimeKeeper.Core;

namespace TimeKeeper.Platform.Windows;

// AD-17. Dispatcher central qui mappe un Type IPC vers un handler C#.
// Toute valeur inconnue -> UnknownCommand.
// Depuis le patch sécurité (issues #1/#2/#3): CheckAuthorization filtre d'abord
// selon la catégorie (Open/Agent/Parent) et l'AuthContext OS-résolu.
public sealed class IpcDispatcher
{
    private readonly ILogger<IpcDispatcher> _logger;
    private readonly SqliteStore _store;
    private readonly PinRateLimiter _rateLimiter;
    private readonly IClock _clock;
    private readonly ActiveSessionsRegistry _sessions;
    private readonly ActionQueue _actions;
    private readonly Watchdog _watchdog;
    private readonly HomeworkModeRegistry _homework;
    private readonly RuleEngine _engine;
    private readonly ParentSessionManager _parentSessions;

    public IpcDispatcher(
        ILogger<IpcDispatcher> logger,
        SqliteStore store,
        PinRateLimiter rateLimiter,
        IClock clock,
        ActiveSessionsRegistry sessions,
        ActionQueue actions,
        Watchdog watchdog,
        HomeworkModeRegistry homework,
        RuleEngine engine,
        ParentSessionManager parentSessions)
    {
        _logger = logger;
        _store = store;
        _rateLimiter = rateLimiter;
        _clock = clock;
        _sessions = sessions;
        _actions = actions;
        _watchdog = watchdog;
        _homework = homework;
        _engine = engine;
        _parentSessions = parentSessions;
    }

    public Task<IpcResponse> DispatchAsync(string type, IpcSender sender, JsonElement? payload, AuthContext auth)
    {
        var denial = CheckAuthorization(type, auth);
        if (denial is not null) return Task.FromResult(denial);

        try
        {
            return type switch
            {
                IpcMessageTypes.Ping => Task.FromResult(HandlePing(sender)),
                IpcMessageTypes.SetInitialPin => Task.FromResult(HandleSetInitialPin(payload)),
                IpcMessageTypes.CheckPin => Task.FromResult(HandleCheckPin(payload, auth)),
                IpcMessageTypes.ChangePin => Task.FromResult(HandleChangePin(payload)),
                IpcMessageTypes.UpsertRule => Task.FromResult(HandleUpsertRule(payload)),
                IpcMessageTypes.DeleteRule => Task.FromResult(HandleDeleteRule(payload)),
                IpcMessageTypes.UpsertAppCategory => Task.FromResult(HandleUpsertAppCategory(payload)),
                IpcMessageTypes.AddChild => Task.FromResult(HandleAddChild(payload)),
                IpcMessageTypes.DeleteChild => Task.FromResult(HandleDeleteChild(payload)),
                IpcMessageTypes.GetConfig => Task.FromResult(HandleGetConfig()),
                IpcMessageTypes.GetSummary => Task.FromResult(HandleGetSummary(payload)),
                IpcMessageTypes.GetActiveSessions => Task.FromResult(HandleGetActiveSessions()),
                IpcMessageTypes.GetForegroundHistory => Task.FromResult(HandleGetForegroundHistory(payload)),
                IpcMessageTypes.ForegroundEvent => Task.FromResult(HandleForegroundEvent(sender, payload)),
                IpcMessageTypes.SessionStarted => Task.FromResult(HandleSessionStarted(sender)),
                IpcMessageTypes.SessionEnded => Task.FromResult(HandleSessionEnded(sender)),
                IpcMessageTypes.ActionAck => Task.FromResult(HandleActionAck(sender, payload)),
                IpcMessageTypes.ForcePause => Task.FromResult(HandleForcePause(payload)),
                IpcMessageTypes.GetWeekSummary => Task.FromResult(HandleGetWeekSummary(payload)),
                IpcMessageTypes.GrantBonus => Task.FromResult(HandleGrantBonus(payload)),
                IpcMessageTypes.SetHomeworkMode => Task.FromResult(HandleSetHomeworkMode(payload)),
                IpcMessageTypes.GetHealth => Task.FromResult(HandleGetHealth()),
                IpcMessageTypes.GetAuthState => Task.FromResult(HandleGetAuthState()),
                _ => Task.FromResult(new IpcResponse(false, ResultCode.UnknownCommand, $"Unknown type: {type}", null)),
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Dispatch failed for type {Type}", type);
            return Task.FromResult(new IpcResponse(false, ResultCode.InternalError, ex.Message, null));
        }
    }

    // Gatekeeper central (issue #2). Trois catégories:
    //  Open        -> toujours OK (rate-limiter protège CheckPin).
    //  AgentOnly   -> OK; l'identité OS est déjà substituée côté IpcServer.
    //  ParentOnly  -> admin Windows OU token émis par CheckPin lié au SID OS.
    //                 SetInitialPin: admin uniquement (pas de token possible).
    private IpcResponse? CheckAuthorization(string type, AuthContext auth)
    {
        if (IpcMessageCategory.Open.Contains(type)) return null;
        if (IpcMessageCategory.AgentOnly.Contains(type)) return null;
        if (IpcMessageCategory.ParentOnly.Contains(type))
        {
            if (type == IpcMessageTypes.SetInitialPin)
            {
                if (auth.IsAdministrator) return null;
                _logger.LogWarning("Denied SetInitialPin from non-admin {Sid} ({Name})", auth.ResolvedUserSid, auth.ResolvedUserName);
                return Err(ResultCode.AdminRequired, "Seul un administrateur Windows peut initialiser le PIN.");
            }
            if (auth.IsAdministrator) return null;
            if (_parentSessions.IsValid(auth.SuppliedAuthToken, auth.ResolvedUserSid)) return null;
            _logger.LogWarning("Denied {Type} from {Sid} ({Name}) — not admin, no valid token", type, auth.ResolvedUserSid, auth.ResolvedUserName);
            return Err(ResultCode.ParentAuthRequired, "Authentification parent requise (PIN).");
        }
        return Err(ResultCode.UnknownCommand, $"Unknown type: {type}");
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
        return Ok(null);
    }

    private IpcResponse HandleCheckPin(JsonElement? payload, AuthContext auth)
    {
        var dto = Deserialize<CheckPinPayload>(payload) ?? throw new ArgumentException("payload required");
        if (_rateLimiter.IsLocked(_clock.UtcNow)) return Err(ResultCode.PinLockedOut, "PIN locked");
        var hash = _store.GetPinHash();
        if (hash is null) return Err(ResultCode.Unauthorized, "PIN not configured");
        if (!Pbkdf2Hasher.Verify(dto.Pin, hash))
        {
            _rateLimiter.NoteFailure(_clock.UtcNow);
            return Err(ResultCode.PinInvalid, "Wrong PIN");
        }
        _rateLimiter.NoteSuccess();
        var tokenInfo = _parentSessions.IssueToken(auth.ResolvedUserSid);
        _logger.LogInformation("Parent session opened for {Sid} ({Name}) until {Until}",
            auth.ResolvedUserSid, auth.ResolvedUserName, tokenInfo.ExpiresAt);
        return Ok(new CheckPinResult(tokenInfo.Token, tokenInfo.ExpiresAt.UtcDateTime));
    }

    private IpcResponse HandleChangePin(JsonElement? payload)
    {
        var dto = Deserialize<ChangePinPayload>(payload) ?? throw new ArgumentException("payload required");
        if (_rateLimiter.IsLocked(_clock.UtcNow)) return Err(ResultCode.PinLockedOut, "PIN locked");
        var hash = _store.GetPinHash();
        if (hash is null) return Err(ResultCode.Unauthorized, "PIN not configured");
        if (!Pbkdf2Hasher.Verify(dto.OldPin, hash))
        {
            _rateLimiter.NoteFailure(_clock.UtcNow);
            return Err(ResultCode.PinInvalid, "Wrong PIN");
        }
        _rateLimiter.NoteSuccess();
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
            // Issue #9: padder avec Unlimited (-1), pas 0. Sinon une liste
            // malformée fermerait la semaine entière au lieu de laisser passer.
            var padded = new int[7];
            for (var i = 0; i < 7; i++)
            {
                padded[i] = i < dailyLimits.Count ? dailyLimits[i] : PolicyEvaluator.Unlimited;
            }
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
            Enum.TryParse<EndAction>(r.EndAction.ToString(), out var act) ? act : EndAction.CloseApps,
            Math.Clamp(r.FunMessageRepeats, 1, 20));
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
        var domainType = (TimeKeeper.Core.AppTypeKind)(int)dto.Category.Type;
        _store.UpsertAppCategory(new AppCategory(dto.Category.UserSid, dto.Category.ExecutableName, domainType));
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

    // Plan Partie A: supprime du suivi uniquement. Le compte Windows est intact.
    private IpcResponse HandleDeleteChild(JsonElement? payload)
    {
        var dto = Deserialize<DeleteChildPayload>(payload) ?? throw new ArgumentException("payload required");
        if (string.IsNullOrWhiteSpace(dto.UserSid))
        {
            return Err(ResultCode.InternalError, "UserSid est obligatoire.");
        }
        _store.DeleteChild(dto.UserSid);
        _homework.Disable(dto.UserSid);
        _logger.LogInformation("Child {Sid} removed from tracking", dto.UserSid);
        return Ok(null);
    }

    private IpcResponse HandleGetConfig()
    {
        var rules = _store.ListRules().Select(r => new RuleRecord(
            r.RuleId, r.UserSid, r.Name,
            r.WarningThresholdSeconds,
            r.DailyLimitsPerDay.ToList(),
            r.TimeSlots.Select(s => new TimeSlotRecord(s.StartHour, s.EndHour, s.MaxMinutes)).ToList(),
            Enum.TryParse<EndActionType>(r.EndAction.ToString(), out var t) ? t : EndActionType.CloseApps,
            r.FunMessageRepeats)).ToList();
        var apps = _store.ListAppCategories().Select(a => new AppCategoryRecord(
            a.UserSid, a.ExecutableName, (Contracts.AppTypeKind)(int)a.Type)).ToList();
        var kids = _store.ListChildren().Select(c => new ChildRecord(c.Sid, c.Name)).ToList();
        // Plan Partie C: pré-remplir avec les apps vues dans les 7 derniers jours
        // pour que le parent puisse les classer même avant qu'une catégorie n'existe.
        var sevenDaysAgoUtc = _clock.UtcNow.AddDays(-7).UtcDateTime;
        var observed = _store.ListObservedApps(sevenDaysAgoUtc)
            .Select(o => new ObservedAppRecord(o.UserSid, o.ExecutableName))
            .ToList();
        return Ok(new ConfigResult(rules, apps, kids, _store.GetPinHash() is not null, observed));
    }

    private IpcResponse HandleGetAuthState()
        => Ok(new AuthStateResult(_store.GetPinHash() is not null));

    // --- Summary & history ---

    private IpcResponse HandleGetSummary(JsonElement? payload)
    {
        var dto = Deserialize<GetSummaryPayload>(payload) ?? new GetSummaryPayload(null, SummaryPeriod.Today);
        var today = _clock.TodayLocal();
        var children = _store.ListChildren();
        var categories = _store.ListAppCategories();
        var rules = _store.ListRules();

        var rows = children
            .Where(c => dto.UserSid is null || string.Equals(c.Sid, dto.UserSid, StringComparison.OrdinalIgnoreCase))
            .Select(c =>
            {
                var samples = _store.GetForegroundEventsForLocalDay(c.Sid, today, _clock.LocalTimeZone);
                var counted = RuleEngine.FilterCounted(samples, categories, c.Sid).ToList();
                var totalSec = counted.Sum(s => (long)s.DurationSeconds);
                var rule = rules.FirstOrDefault(r => r.UserSid == c.Sid);
                var limit = rule?.DailyLimitForToday(_clock.NowLocal()) ?? 0;
                var appRows = samples
                    .GroupBy(s => s.ExecutableName)
                    .Select(g =>
                    {
                        var cat = categories.FirstOrDefault(x => x.UserSid == c.Sid && x.ExecutableName == g.Key);
                        var type = cat is null ? Contracts.AppTypeKind.NotCounted : (Contracts.AppTypeKind)(int)cat.Type;
                        return new SummaryAppRow(
                            g.Key,
                            (int)(g.Sum(s => (long)s.DurationSeconds) / 60),
                            type);
                    })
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
        // Issue #6: dto.FromUtc est interprété comme un jour LOCAL (c'est le jour
        // que le dashboard affiche à l'utilisateur).
        var day = DateOnly.FromDateTime(dto.FromUtc);
        var samples = _store.GetForegroundEventsForLocalDay(dto.UserSid, day, _clock.LocalTimeZone);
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

    // Historique semaine : 7 derniers jours (aujourd'hui + 6 precedents).
    // Renvoie minutes consommées ET limite applicable pour chaque jour
    // (prend en compte le DaysMask de la règle + bonus eventuel).
    private IpcResponse HandleGetWeekSummary(JsonElement? payload)
    {
        var dto = Deserialize<GetWeekSummaryPayload>(payload) ?? new GetWeekSummaryPayload(null);
        // Issue #6: fenêtre en jours locaux.
        var today = _clock.TodayLocal();
        var from = today.AddDays(-6);
        var tz = _clock.LocalTimeZone;
        var children = _store.ListChildren()
            .Where(c => dto.UserSid is null || string.Equals(c.Sid, dto.UserSid, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var rules = _store.ListRules();
        var categories = _store.ListAppCategories();
        var kids = new List<WeekChildSummary>();
        foreach (var c in children)
        {
            var samples = _store.GetForegroundEventsInLocalRange(c.Sid, from, today, tz);
            var counted = RuleEngine.FilterCounted(samples, categories, c.Sid).ToList();
            var rule = rules.FirstOrDefault(r => string.Equals(r.UserSid, c.Sid, StringComparison.OrdinalIgnoreCase));

            var days = new List<WeekDayRow>();
            for (var i = 0; i < 7; i++)
            {
                var day = from.AddDays(i);
                var dayStr = day.ToString("yyyy-MM-dd");
                // Projection UTC -> jour LOCAL pour regrouper.
                var seconds = counted
                    .Where(s => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(s.StartedAtUtc, tz).DateTime).ToString("yyyy-MM-dd") == dayStr)
                    .Sum(s => (long)s.DurationSeconds);
                var minutes = (int)(seconds / 60);

                var limit = 0;
                if (rule is not null && rule.DailyLimitsPerDay.Count == 7)
                {
                    var dow = (int)day.DayOfWeek;
                    limit = rule.DailyLimitsPerDay[dow];
                }
                limit += _store.GetBonusMinutes(c.Sid, day);

                var date = day.ToDateTime(TimeOnly.MinValue);
                days.Add(new WeekDayRow(date, minutes, limit));
            }
            kids.Add(new WeekChildSummary(c.Sid, c.Name, days));
        }
        return Ok(new WeekSummaryResult(kids));
    }

    // Bonus temps : +N minutes aujourd'hui pour cet enfant.
    private IpcResponse HandleGrantBonus(JsonElement? payload)
    {
        var dto = Deserialize<GrantBonusPayload>(payload) ?? throw new ArgumentException("payload required");
        if (string.IsNullOrWhiteSpace(dto.UserSid)) return Err(ResultCode.InternalError, "UserSid requis");
        if (dto.Minutes == 0) return Err(ResultCode.InternalError, "Minutes doit etre non nul");
        var today = _clock.TodayLocal();
        var newTotal = _store.AddBonusMinutes(dto.UserSid, today, dto.Minutes);
        _logger.LogInformation("Bonus {Min} min granted to {User}, total today = {Total}",
            dto.Minutes, dto.UserSid, newTotal);
        return Ok(newTotal);
    }

    // Mode devoirs : suspend l'enforcement N minutes pour cet enfant.
    private IpcResponse HandleSetHomeworkMode(JsonElement? payload)
    {
        var dto = Deserialize<SetHomeworkModePayload>(payload) ?? throw new ArgumentException("payload required");
        if (string.IsNullOrWhiteSpace(dto.UserSid)) return Err(ResultCode.InternalError, "UserSid requis");
        if (dto.DurationMinutes <= 0)
        {
            _homework.Disable(dto.UserSid);
            _logger.LogInformation("Homework mode disabled for {User}", dto.UserSid);
            return Ok(new HomeworkModeStatus(dto.UserSid, false, null));
        }
        _homework.Enable(dto.UserSid, _clock.UtcNow, dto.DurationMinutes);
        var until = _homework.ActiveUntil(dto.UserSid, _clock.UtcNow);
        _logger.LogInformation("Homework mode enabled for {User} until {Until}", dto.UserSid, until);
        return Ok(new HomeworkModeStatus(dto.UserSid, true, until?.UtcDateTime));
    }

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
}
