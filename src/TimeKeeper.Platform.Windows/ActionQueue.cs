using System.Collections.Concurrent;
using Contracts;

namespace TimeKeeper.Platform.Windows;

// AD-9. File des actions WARNING/ENFORCE à envoyer au UserAgent de chaque session.
// Le UserAgent n'écoute pas un pipe entrant : il poll via Ping.
//
// Issue #7: enforce = at-least-once.
//  - Warnings : fire-and-forget (informatifs, pas critiques).
//  - Enforces : conservés jusqu'à un ACK avec executed=true. Re-livrés après
//    RedeliveryTimeout si pas d'ACK positif. Évite que l'enfant garde son écran
//    jusqu'à minuit si l'ACK se perd.
public sealed class ActionQueue
{
    public static readonly TimeSpan RedeliveryTimeout = TimeSpan.FromMinutes(1);

    private readonly ConcurrentQueue<PendingAction> _warnings = new();
    private readonly ConcurrentDictionary<Guid, PendingEnforce> _enforces = new();

    public void Enqueue(int sessionId, string userSid, EndActionType type, int graceSeconds, string reason)
    {
        var id = Guid.NewGuid();
        _enforces[id] = new PendingEnforce(
            id,
            new PendingAction(sessionId, userSid, type, graceSeconds, reason, IsWarning: false),
            LastDeliveredAtUtc: null);
    }

    public void EnqueueWarning(int sessionId, string userSid, EndActionType type, int remainingSeconds)
    {
        _warnings.Enqueue(new PendingAction(sessionId, userSid, type, remainingSeconds, "warning", IsWarning: true));
    }

    public IReadOnlyList<PendingAction> DrainFor(int sessionId)
        => DrainFor(sessionId, DateTimeOffset.UtcNow);

    public IReadOnlyList<PendingAction> DrainFor(int sessionId, DateTimeOffset nowUtc)
    {
        var list = new List<PendingAction>();

        // Warnings: fire-and-forget. Retirés de la queue à la livraison.
        var retain = new List<PendingAction>();
        while (_warnings.TryDequeue(out var w))
        {
            if (w.SessionId == sessionId) list.Add(w);
            else retain.Add(w);
        }
        foreach (var w in retain) _warnings.Enqueue(w);

        // Enforces: on livre si jamais livré OU si re-livraison due.
        // On marque le timestamp mais on NE retire PAS l'entrée: elle attendra
        // un ACK positif ou expirera au prochain cycle.
        foreach (var entry in _enforces.Values.ToArray())
        {
            if (entry.Action.SessionId != sessionId) continue;
            var canDeliver = entry.LastDeliveredAtUtc is null
                || (nowUtc - entry.LastDeliveredAtUtc.Value) >= RedeliveryTimeout;
            if (!canDeliver) continue;
            _enforces[entry.Id] = entry with { LastDeliveredAtUtc = nowUtc };
            list.Add(entry.Action);
        }

        return list;
    }

    public void NoteAck(int sessionId, EndActionType type, bool executed)
    {
        if (!executed) return;  // on garde pour re-livraison
        var toRemove = _enforces.Values
            .Where(e => e.Action.SessionId == sessionId && e.Action.Type == type)
            .Select(e => e.Id)
            .ToList();
        foreach (var id in toRemove) _enforces.TryRemove(id, out _);
    }

    // Existe-t-il un enforce non acquitté pour cette (session, type) ?
    public bool HasUnacknowledgedEnforce(int sessionId, EndActionType type)
        => _enforces.Values.Any(e => e.Action.SessionId == sessionId && e.Action.Type == type);

    private sealed record PendingEnforce(Guid Id, PendingAction Action, DateTimeOffset? LastDeliveredAtUtc);
}

public sealed record PendingAction(int SessionId, string UserSid, EndActionType Type, int Seconds, string Reason, bool IsWarning);
