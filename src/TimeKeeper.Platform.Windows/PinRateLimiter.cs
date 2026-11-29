namespace TimeKeeper.Platform.Windows;

// AD-8. Rate-limit GLOBAL (pas per-connection) sur les échecs PIN.
//
// Issue #4:
//  - État persisté sur parent_config -> survit à un redémarrage du service.
//  - Compteur CUMULÉ (pas remis à zéro au lockout) -> backoff exponentiel.
//  - Backoff: 60 s, 2 min, 4 min, ... plafonné 1 h.
//  - Seul un succès remet le compteur à zéro.
public sealed class PinRateLimiter
{
    public const int LockoutStepSize = 3;
    public const int MaxBackoffSeconds = 3600;
    public const int BaseLockoutSeconds = 60;

    private readonly object _gate = new();
    private readonly SqliteStore _store;
    private int _failedAttempts;
    private DateTimeOffset? _lockoutUntilUtc;

    public PinRateLimiter(SqliteStore store)
    {
        _store = store;
        var (fa, until) = _store.GetPinLimiterState();
        _failedAttempts = fa;
        _lockoutUntilUtc = until;
    }

    public bool IsLocked(DateTimeOffset nowUtc)
    {
        lock (_gate) return _lockoutUntilUtc.HasValue && nowUtc < _lockoutUntilUtc.Value;
    }

    public void NoteFailure(DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            _failedAttempts++;
            // Tous les LockoutStepSize échecs, on arme un nouveau lockout en
            // escalade. On NE remet PAS _failedAttempts à zéro -> le compteur
            // cumulé garde l'historique et fait croître la durée.
            if (_failedAttempts % LockoutStepSize == 0)
            {
                _lockoutUntilUtc = nowUtc + ComputeLockout(_failedAttempts);
            }
            _store.SetPinLimiterState(_failedAttempts, _lockoutUntilUtc);
        }
    }

    public void NoteSuccess()
    {
        lock (_gate)
        {
            _failedAttempts = 0;
            _lockoutUntilUtc = null;
            _store.SetPinLimiterState(0, null);
        }
    }

    public TimeSpan RemainingLockout(DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            if (!_lockoutUntilUtc.HasValue) return TimeSpan.Zero;
            var delta = _lockoutUntilUtc.Value - nowUtc;
            return delta > TimeSpan.Zero ? delta : TimeSpan.Zero;
        }
    }

    // Backoff exponentiel : 3 échecs -> 60 s, 6 -> 2 min, 9 -> 4 min, ... max 1 h.
    public static TimeSpan ComputeLockout(int totalFailures)
    {
        var steps = Math.Max(0, (totalFailures / LockoutStepSize) - 1);
        var seconds = (long)BaseLockoutSeconds * (long)Math.Pow(2, Math.Min(steps, 6));
        return TimeSpan.FromSeconds(Math.Min(seconds, MaxBackoffSeconds));
    }
}
