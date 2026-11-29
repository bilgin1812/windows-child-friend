using System.Collections.Concurrent;

namespace TimeKeeper.Platform.Windows;

// Feature D - Mode devoirs.
// Pendant que ce mode est actif pour un enfant, le budget ticker ne declenche
// ni ACTION_WARNING ni ACTION_ENFORCE pour cet enfant. Les events foreground
// sont toujours comptabilises dans la DB (pour l'historique) mais aucune
// coupure n'est provoquee. Etat in-memory : disparait au redemarrage du service.
public sealed class HomeworkModeRegistry
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _until = new(StringComparer.OrdinalIgnoreCase);

    public void Enable(string userSid, DateTimeOffset nowUtc, int durationMinutes)
    {
        if (durationMinutes <= 0) { Disable(userSid); return; }
        _until[userSid] = nowUtc.AddMinutes(durationMinutes);
    }

    public void Disable(string userSid) => _until.TryRemove(userSid, out _);

    public bool IsActive(string userSid, DateTimeOffset nowUtc)
    {
        if (!_until.TryGetValue(userSid, out var until)) return false;
        if (nowUtc < until) return true;
        _until.TryRemove(userSid, out _);
        return false;
    }

    public DateTimeOffset? ActiveUntil(string userSid, DateTimeOffset nowUtc)
        => IsActive(userSid, nowUtc) ? _until[userSid] : null;
}
