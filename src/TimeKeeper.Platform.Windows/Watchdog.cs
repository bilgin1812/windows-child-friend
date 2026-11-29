using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace TimeKeeper.Platform.Windows;

// AD-15. Watchdog du UserAgent par session.
// - Chaque Ping recu met a jour LastHeartbeatUtc.
// - Un timer verifie periodiquement les sessions online : si 3 misses consecutifs
//   (15s par defaut), on tente respawn via CreateProcessAsUser (necessite un
//   chemin d executable et le token user). Apres 3 respawns echoues en 2 min,
//   fail-safe = WTSDisconnectSession.
// - En plus, a chaque tick, on enumere les sessions Windows actives et on
//   verifie si un enfant connu est logge sans que UserAgent ne tourne. Si oui
//   et pas de respawn recent, on le spawn. Couvre le cas ou HKLM Run serait
//   desactive par un GPO ou non encore declenche.
public sealed class Watchdog
{
    public const int HeartbeatIntervalSeconds = 5;
    public const int MaxMissedHeartbeats = 3;
    public const int MaxRespawnAttempts = 3;
    public const int RespawnWindowSeconds = 120;
    public const int ProactiveSpawnCooldownSeconds = 30;

    private readonly ILogger<Watchdog> _logger;
    private readonly ActiveSessionsRegistry _registry;
    private readonly SqliteStore _store;
    private readonly string? _userAgentExePath;

    private readonly ConcurrentDictionary<int, SessionHealth> _health = new();
    private readonly ConcurrentDictionary<int, DateTimeOffset> _lastProactiveSpawn = new();

    public Watchdog(ILogger<Watchdog> logger, ActiveSessionsRegistry registry, SqliteStore store, string? userAgentExePath)
    {
        _logger = logger;
        _registry = registry;
        _store = store;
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
        EnsureAgentsForKnownChildren(nowUtc);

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

    // Enumere les sessions Windows actives, verifie si un enfant connu est logge
    // sans UserAgent tournant, et le spawn si besoin. Cooldown pour eviter les
    // boucles. Appele par Tick (toutes les 5s).
    private void EnsureAgentsForKnownChildren(DateTimeOffset nowUtc)
    {
        IReadOnlyList<(string Sid, string Name)> children;
        try { children = _store.ListChildren(); }
        catch (Exception ex) { _logger.LogWarning(ex, "Impossible de lister les enfants"); return; }
        if (children.Count == 0) return;

        var knownSids = new HashSet<string>(
            children.Select(c => c.Sid),
            StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<(int SessionId, WtsInterop.WTS_CONNECTSTATE_CLASS State, string Station)> sessions;
        try { sessions = WtsInterop.EnumerateSessions(); }
        catch (Exception ex) { _logger.LogWarning(ex, "WTSEnumerateSessions a echoue"); return; }

        foreach (var (sessionId, state, _) in sessions)
        {
            // Seulement les sessions user en etat Active (logge, ecran interactif)
            if (state != WtsInterop.WTS_CONNECTSTATE_CLASS.WTSActive) continue;
            // Skip Session 0 (service) et Session 65536 (console RDP admin typique)
            if (sessionId <= 0) continue;

            string? userSid;
            try { userSid = WtsInterop.TryGetUserSidForSession(sessionId); }
            catch { continue; }
            if (string.IsNullOrEmpty(userSid)) continue;
            if (!knownSids.Contains(userSid)) continue;

            // Un heartbeat recent ? Si oui, UserAgent tourne deja.
            var hasRecentHeartbeat = _health.TryGetValue(sessionId, out var h)
                && (nowUtc - h.LastHeartbeatUtc).TotalSeconds < (MaxMissedHeartbeats + 1) * HeartbeatIntervalSeconds;
            if (hasRecentHeartbeat) continue;

            // Un spawn proactif recent ? Cooldown pour eviter de spawn en boucle.
            if (_lastProactiveSpawn.TryGetValue(sessionId, out var lastSpawn)
                && (nowUtc - lastSpawn).TotalSeconds < ProactiveSpawnCooldownSeconds)
            {
                continue;
            }

            _logger.LogInformation(
                "Enfant {Sid} detecte dans session {SessionId} sans UserAgent actif, spawn proactif",
                userSid, sessionId);
            _lastProactiveSpawn[sessionId] = nowUtc;
            _ = TryRespawn(sessionId);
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
