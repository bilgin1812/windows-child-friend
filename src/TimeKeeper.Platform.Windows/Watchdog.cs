using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace TimeKeeper.Platform.Windows;

// AD-15. Watchdog du UserAgent par session.
// - Chaque Ping reçu met à jour LastHeartbeatUtc.
// - Un timer vérifie périodiquement les sessions online : si 3 misses consécutifs
//   (15s par défaut), on tente respawn via CreateProcessAsUser (nécessite un
//   chemin d'exécutable et le token user). Après 3 respawns échoués en 2 min,
//   fail-safe = WTSDisconnectSession.
public sealed class Watchdog
{
    public const int HeartbeatIntervalSeconds = 5;
    public const int MaxMissedHeartbeats = 3;
    public const int MaxRespawnAttempts = 3;
    public const int RespawnWindowSeconds = 120;

    private readonly ILogger<Watchdog> _logger;
    private readonly ActiveSessionsRegistry _registry;
    private readonly string? _userAgentExePath;

    private readonly ConcurrentDictionary<int, SessionHealth> _health = new();

    public Watchdog(ILogger<Watchdog> logger, ActiveSessionsRegistry registry, string? userAgentExePath)
    {
        _logger = logger;
        _registry = registry;
        _userAgentExePath = userAgentExePath;
    }

    public void NoteHeartbeat(int sessionId, DateTimeOffset nowUtc)
    {
        _health.AddOrUpdate(
            sessionId,
            _ => new SessionHealth(nowUtc, Array.Empty<DateTimeOffset>()),
            (_, old) => old with { LastHeartbeatUtc = nowUtc });
    }

    public void Tick(DateTimeOffset nowUtc)
    {
        foreach (var session in _registry.OnlineSessions.ToList())
        {
            var sid = session.SessionId;
            if (!_health.TryGetValue(sid, out var h))
            {
                _health[sid] = new SessionHealth(nowUtc, Array.Empty<DateTimeOffset>());
                continue;
            }

            var age = (nowUtc - h.LastHeartbeatUtc).TotalSeconds;
            if (age < MaxMissedHeartbeats * HeartbeatIntervalSeconds) continue;

            _logger.LogWarning("UserAgent in session {Sid} missed heartbeats, attempting respawn", sid);
            var newAttempts = h.RespawnAttempts
                .Where(t => (nowUtc - t).TotalSeconds <= RespawnWindowSeconds)
                .Append(nowUtc)
                .ToArray();

            _health[sid] = h with { RespawnAttempts = newAttempts };

            var ok = TryRespawn(sid);
            if (!ok && newAttempts.Length >= MaxRespawnAttempts)
            {
                _logger.LogError("Fail-safe : disconnecting session {Sid} after repeated respawn failures", sid);
                try
                {
                    WtsInterop.WTSDisconnectSession(IntPtr.Zero, sid, bWait: true);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "WTSDisconnectSession failed");
                }
            }
        }
    }

    private bool TryRespawn(int sessionId)
    {
        if (string.IsNullOrEmpty(_userAgentExePath) || !File.Exists(_userAgentExePath))
        {
            _logger.LogError("UserAgent exe path not configured or missing: {Path}", _userAgentExePath);
            return false;
        }
        var token = IntPtr.Zero;
        try
        {
            token = WtsInterop.OpenUserTokenOrThrow(sessionId);
            var pid = Advapi32Interop.LaunchProcessInSession(
                token, $"\"{_userAgentExePath}\"",
                Path.GetDirectoryName(_userAgentExePath));
            _logger.LogInformation("Respawned UserAgent in session {Sid}, pid {Pid}", sessionId, pid);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Respawn failed for session {Sid}", sessionId);
            return false;
        }
        finally
        {
            if (token != IntPtr.Zero) WtsInterop.CloseHandle(token);
        }
    }

    private sealed record SessionHealth(DateTimeOffset LastHeartbeatUtc, DateTimeOffset[] RespawnAttempts);
}
