namespace TimeKeeper.Platform.Windows;

// AD-8. Rate-limit GLOBAL (pas per-connection) sur les échecs PIN.
// 3 échecs consécutifs tous canaux confondus -> lock 60s.
public sealed class PinRateLimiter
{
    private readonly object _gate = new();
    private readonly int _maxAttempts;
    private readonly TimeSpan _lockoutDuration;
    private int _consecutiveFailures;
    private DateTimeOffset _lockoutUntilUtc = DateTimeOffset.MinValue;

    public PinRateLimiter(int maxAttempts = 3, TimeSpan? lockoutDuration = null)
    {
        _maxAttempts = maxAttempts;
        _lockoutDuration = lockoutDuration ?? TimeSpan.FromSeconds(60);
    }

    public bool IsLocked(DateTimeOffset nowUtc)
    {
        lock (_gate) return nowUtc < _lockoutUntilUtc;
    }

    public void NoteFailure(DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            _consecutiveFailures++;
            if (_consecutiveFailures >= _maxAttempts)
            {
                _lockoutUntilUtc = nowUtc + _lockoutDuration;
                _consecutiveFailures = 0;
            }
        }
    }

    public void NoteSuccess()
    {
        lock (_gate)
        {
            _consecutiveFailures = 0;
            _lockoutUntilUtc = DateTimeOffset.MinValue;
        }
    }

    public TimeSpan RemainingLockout(DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            var delta = _lockoutUntilUtc - nowUtc;
            return delta > TimeSpan.Zero ? delta : TimeSpan.Zero;
        }
    }
}
