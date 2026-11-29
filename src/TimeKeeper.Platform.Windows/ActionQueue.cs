using System.Collections.Concurrent;
using Contracts;

namespace TimeKeeper.Platform.Windows;

// AD-9. File des actions WARNING/ENFORCE à envoyer au UserAgent de chaque session.
// Le UserAgent n'écoute pas un pipe entrant : il poll via Ping. Pour simplifier, on
// les stocke ici et on les push dans une liste polled, consommée par un canal
// IPC séparé que le UserAgent ouvre pour recevoir.
// Modèle choisi : poll by UserAgent (via nouvelle requête GetPendingActions).
public sealed class ActionQueue
{
    private readonly ConcurrentQueue<PendingAction> _queue = new();
    private readonly ConcurrentDictionary<(int sessionId, EndActionType type), DateTimeOffset> _acks = new();

    public void Enqueue(int sessionId, string userSid, EndActionType type, int graceSeconds, string reason)
    {
        _queue.Enqueue(new PendingAction(sessionId, userSid, type, graceSeconds, reason, false));
    }

    public void EnqueueWarning(int sessionId, string userSid, EndActionType type, int remainingSeconds)
    {
        _queue.Enqueue(new PendingAction(sessionId, userSid, type, remainingSeconds, "warning", true));
    }

    public IReadOnlyList<PendingAction> DrainFor(int sessionId)
    {
        var list = new List<PendingAction>();
        var retain = new List<PendingAction>();
        while (_queue.TryDequeue(out var action))
        {
            if (action.SessionId == sessionId) list.Add(action);
            else retain.Add(action);
        }
        foreach (var a in retain) _queue.Enqueue(a);
        return list;
    }

    public void NoteAck(int sessionId, EndActionType type, bool executed)
    {
        _ = executed;
        _acks[(sessionId, type)] = DateTimeOffset.UtcNow;
    }

    public bool HasRecentAck(int sessionId, EndActionType type, TimeSpan window, DateTimeOffset nowUtc)
        => _acks.TryGetValue((sessionId, type), out var t) && (nowUtc - t) <= window;
}

public sealed record PendingAction(int SessionId, string UserSid, EndActionType Type, int Seconds, string Reason, bool IsWarning);
