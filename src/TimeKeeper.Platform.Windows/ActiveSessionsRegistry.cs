using System.Collections.Concurrent;

namespace TimeKeeper.Platform.Windows;

// Registre in-memory des sessions actives (AD-16).
// Met à jour à partir des events WTS + IPC SessionStarted/SessionEnded.
public sealed class ActiveSessionsRegistry
{
    private readonly ConcurrentDictionary<int, SessionEntry> _sessions = new();

    public int OnlineCount => _sessions.Values.Count(s => s.IsOnline);

    public void MarkOnline(int sessionId, string userSid, DateTimeOffset nowUtc)
    {
        _sessions.AddOrUpdate(
            sessionId,
            _ => new SessionEntry(sessionId, userSid, true, nowUtc),
            (_, old) => old with { UserSid = userSid, IsOnline = true, StartedAtUtc = nowUtc });
    }

    public void MarkOffline(int sessionId)
    {
        if (_sessions.TryGetValue(sessionId, out var entry))
        {
            _sessions[sessionId] = entry with { IsOnline = false };
        }
    }

    public IReadOnlyList<ActiveSessionSnapshot> Snapshot(DateTimeOffset nowUtc)
        => _sessions.Values
            .Select(s => new ActiveSessionSnapshot(
                s.SessionId, s.UserSid, s.IsOnline,
                (int)Math.Max(0, (nowUtc - s.StartedAtUtc).TotalMinutes)))
            .ToList();

    public IEnumerable<int> OnlineSessionIdsForSid(string userSid)
        => _sessions.Values.Where(s => s.IsOnline && string.Equals(s.UserSid, userSid, StringComparison.OrdinalIgnoreCase)).Select(s => s.SessionId);

    public IEnumerable<SessionEntry> OnlineSessions => _sessions.Values.Where(s => s.IsOnline);

    public sealed record SessionEntry(int SessionId, string UserSid, bool IsOnline, DateTimeOffset StartedAtUtc);
}

public sealed record ActiveSessionSnapshot(int SessionId, string UserSid, bool IsOnline, int MinutesInSession);
