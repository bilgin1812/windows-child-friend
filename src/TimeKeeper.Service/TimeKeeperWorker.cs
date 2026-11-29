using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Contracts;
using TimeKeeper.Core;
using TimeKeeper.Platform.Windows;

namespace TimeKeeper.Service;

// Hôte principal (AD-1). Compose : IpcServer (I/O), Watchdog tick, Budget ticker.
public sealed class TimeKeeperWorker : BackgroundService
{
    private readonly ILogger<TimeKeeperWorker> _logger;
    private readonly IpcServer _ipc;
    private readonly Watchdog _watchdog;
    private readonly ActiveSessionsRegistry _sessions;
    private readonly ActionQueue _actions;
    private readonly SqliteStore _store;
    private readonly RuleEngine _engine;
    private readonly IClock _clock;
    private readonly HomeworkModeRegistry _homework;

    private readonly Dictionary<(string sid, DateOnly day), PolicyPhase> _lastPhase = new();

    public TimeKeeperWorker(
        ILogger<TimeKeeperWorker> logger,
        IpcServer ipc,
        Watchdog watchdog,
        ActiveSessionsRegistry sessions,
        ActionQueue actions,
        SqliteStore store,
        RuleEngine engine,
        IClock clock,
        HomeworkModeRegistry homework)
    {
        _logger = logger;
        _ipc = ipc;
        _watchdog = watchdog;
        _sessions = sessions;
        _actions = actions;
        _store = store;
        _engine = engine;
        _clock = clock;
        _homework = homework;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("TimeKeeper started at {Time}", _clock.UtcNow);
        var ipcTask = _ipc.RunAsync(stoppingToken);
        var watchdogTask = RunWatchdogAsync(stoppingToken);
        var budgetTask = RunBudgetTickerAsync(stoppingToken);
        await Task.WhenAll(ipcTask, watchdogTask, budgetTask).ConfigureAwait(false);
    }

    private async Task RunWatchdogAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { _watchdog.Tick(_clock.UtcNow); }
            catch (Exception ex) { _logger.LogError(ex, "Watchdog tick error"); }

            try { await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task RunBudgetTickerAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { EvaluateBudgets(); }
            catch (Exception ex) { _logger.LogError(ex, "Budget evaluation error"); }

            try { await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void EvaluateBudgets()
    {
        // Issue #6: jour budgétaire en heure locale.
        var today = _clock.TodayLocal();
        foreach (var session in _sessions.OnlineSessions.ToList())
        {
            // Mode devoirs : budget evalue mais aucune action emise.
            if (_homework.IsActive(session.UserSid, _clock.UtcNow))
            {
                _lastPhase[(session.UserSid, today)] = PolicyPhase.WithinBudget;
                continue;
            }

            var rule = _store.FindActiveRuleFor(session.UserSid);
            if (rule is null) continue;
            var samples = _store.GetForegroundEventsForLocalDay(session.UserSid, today, _clock.LocalTimeZone);
            var categories = _store.ListAppCategories();

            var bonus = _store.GetBonusMinutes(session.UserSid, today);
            var verdict = _engine.Evaluate(samples, categories, rule, bonus);
            var key = (session.UserSid, today);
            var last = _lastPhase.TryGetValue(key, out var lp) ? lp : PolicyPhase.WithinBudget;

            if (verdict.Phase == PolicyPhase.Warning && last != PolicyPhase.Warning && last != PolicyPhase.Enforce)
            {
                var type = EndActionTypeMap(rule.EndAction);
                _actions.EnqueueWarning(session.SessionId, session.UserSid, type, verdict.RemainingSeconds);
                _logger.LogInformation("Warning queued for session {Sid} ({User}) at {Rem}s remaining",
                    session.SessionId, session.UserSid, verdict.RemainingSeconds);
            }
            else if (verdict.Phase == PolicyPhase.Enforce)
            {
                // Issue #7: tant que la phase reste Enforce, on garantit qu'un
                // enforce est en file. ActionQueue dédoublonne via (session, type)
                // et re-livre après RedeliveryTimeout si pas d'ACK positif.
                var type = EndActionTypeMap(rule.EndAction);
                if (!_actions.HasUnacknowledgedEnforce(session.SessionId, type))
                {
                    var grace = type == EndActionType.CloseApps ? 10 : 0;
                    _actions.Enqueue(session.SessionId, session.UserSid, type, grace, "daily limit reached");
                    _logger.LogInformation("Enforce queued for session {Sid} ({User}), action {Type}",
                        session.SessionId, session.UserSid, type);
                }
            }

            _lastPhase[key] = verdict.Phase;

            _store.UpsertDailyBudgetConsumed(
                session.UserSid, today, verdict.DayConsumedSeconds,
                verdict.DailyLimitMinutes, rule.RuleId);
        }
    }

    private static EndActionType EndActionTypeMap(EndAction act) => act switch
    {
        EndAction.LockScreen => EndActionType.LockScreen,
        EndAction.Overlay => EndActionType.Overlay,
        EndAction.FunMessage => EndActionType.FunMessage,
        _ => EndActionType.CloseApps,
    };
}
