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

    // Plan Partie B: planning explicite pour FunMessage.
    // - Chaque enqueue fixe RemainingShows (total 1..N, 1 = one-shot).
    // - Entre deux affichages : 5 min avant le 2e, 3 min avant chaque suivant.
    //   La fenêtre s'auto-ferme côté UserAgent au bout de 10 s.
    public static readonly TimeSpan FunMessageDelayBeforeSecondShow = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan FunMessageDelayBetweenLaterShows = TimeSpan.FromMinutes(3);

    private readonly ConcurrentQueue<PendingAction> _warnings = new();
    private readonly ConcurrentDictionary<Guid, PendingEnforce> _enforces = new();

    public void Enqueue(int sessionId, string userSid, EndActionType type, int graceSeconds, string reason)
        => EnqueueInternal(sessionId, userSid, type, graceSeconds, reason, remainingShows: null);

    // Plan Partie B: enqueue d'un FunMessage avec un nombre total d'affichages.
    // remainingShows = 1 revient à un comportement one-shot (la file retire
    // l'entrée après la première livraison, pas de re-livraison même sans ACK).
    public void EnqueueFunMessage(int sessionId, string userSid, string reason, int totalShows)
        => EnqueueInternal(sessionId, userSid, EndActionType.FunMessage, 0, reason,
            remainingShows: Math.Max(1, totalShows));

    private void EnqueueInternal(int sessionId, string userSid, EndActionType type, int graceSeconds,
        string reason, int? remainingShows)
    {
        var id = Guid.NewGuid();
        _enforces[id] = new PendingEnforce(
            id,
            new PendingAction(sessionId, userSid, type, graceSeconds, reason, IsWarning: false),
            LastDeliveredAtUtc: null,
            RemainingShows: remainingShows,
            NextDeliverAtUtc: null);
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

        // Enforces: deux régimes.
        //  - Régime "repeat" (FunMessage avec RemainingShows) : planning explicite.
        //    On livre à NextDeliverAtUtc, puis on programme la prochaine livraison
        //    (ou on retire l'entrée si plus d'affichages à faire).
        //  - Régime "at-least-once" (le défaut historique) : on re-livre toutes les
        //    RedeliveryTimeout tant que pas d'ACK positif.
        foreach (var entry in _enforces.Values.ToArray())
        {
            if (entry.Action.SessionId != sessionId) continue;

            if (entry.RemainingShows is int remaining)
            {
                var due = entry.NextDeliverAtUtc ?? nowUtc;
                if (nowUtc < due) continue;
                list.Add(entry.Action);
                var nextRemaining = remaining - 1;
                if (nextRemaining <= 0)
                {
                    _enforces.TryRemove(entry.Id, out _);
                    continue;
                }
                // Si c'était la toute première livraison (LastDeliveredAtUtc est
                // encore null à ce point), la prochaine est le "2e show" et attend
                // 5 min. Sinon (show 3, 4, ...), 3 min entre chaque.
                var delay = entry.LastDeliveredAtUtc is null
                    ? FunMessageDelayBeforeSecondShow
                    : FunMessageDelayBetweenLaterShows;
                _enforces[entry.Id] = entry with
                {
                    LastDeliveredAtUtc = nowUtc,
                    RemainingShows = nextRemaining,
                    NextDeliverAtUtc = nowUtc + delay,
                };
                continue;
            }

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
        // Les entrées en régime "repeat" (RemainingShows != null) sont gérées
        // par le planning et retirées par DrainFor — on ne les touche pas ici,
        // sinon un ACK positif court-circuiterait les répétitions.
        var toRemove = _enforces.Values
            .Where(e => e.Action.SessionId == sessionId
                        && e.Action.Type == type
                        && e.RemainingShows is null)
            .Select(e => e.Id)
            .ToList();
        foreach (var id in toRemove) _enforces.TryRemove(id, out _);
    }

    // Existe-t-il un enforce non acquitté pour cette (session, type) ?
    public bool HasUnacknowledgedEnforce(int sessionId, EndActionType type)
        => _enforces.Values.Any(e => e.Action.SessionId == sessionId && e.Action.Type == type);

    private sealed record PendingEnforce(
        Guid Id,
        PendingAction Action,
        DateTimeOffset? LastDeliveredAtUtc,
        int? RemainingShows,
        DateTimeOffset? NextDeliverAtUtc);
}

public sealed record PendingAction(int SessionId, string UserSid, EndActionType Type, int Seconds, string Reason, bool IsWarning);
