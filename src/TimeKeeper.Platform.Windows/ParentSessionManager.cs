using System.Security.Cryptography;
using TimeKeeper.Core;

namespace TimeKeeper.Platform.Windows;

// Jetons de session parent (issue #2).
// Émis par CheckPin après vérification du PIN. Lie le token au SID OS résolu du
// client appelant — un autre utilisateur qui vole le token ne peut pas s'en
// servir car le dispatcher vérifie (token, resolvedSid) ensemble.
// TTL glissant : chaque usage repousse l'expiration.
// Stockage mémoire uniquement : restart du service invalide tous les tokens.
public sealed class ParentSessionManager
{
    public static readonly TimeSpan TokenTtl = TimeSpan.FromMinutes(15);

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _tokens = new(StringComparer.Ordinal);
    private readonly IClock _clock;

    public ParentSessionManager(IClock clock)
    {
        _clock = clock;
    }

    public TokenInfo IssueToken(string userSid)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var expiresAt = _clock.UtcNow + TokenTtl;
        lock (_gate)
        {
            _tokens[token] = new Entry(userSid, expiresAt);
            Cleanup_NoLock(_clock.UtcNow);
        }
        return new TokenInfo(token, expiresAt);
    }

    public bool IsValid(string? token, string userSid)
    {
        if (string.IsNullOrEmpty(token)) return false;
        lock (_gate)
        {
            if (!_tokens.TryGetValue(token, out var entry)) return false;
            var now = _clock.UtcNow;
            if (now >= entry.ExpiresAt)
            {
                _tokens.Remove(token);
                return false;
            }
            if (!string.Equals(entry.UserSid, userSid, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            _tokens[token] = entry with { ExpiresAt = now + TokenTtl };
            return true;
        }
    }

    public void Revoke(string token)
    {
        lock (_gate) { _tokens.Remove(token); }
    }

    private void Cleanup_NoLock(DateTimeOffset now)
    {
        List<string>? expired = null;
        foreach (var kv in _tokens)
        {
            if (now >= kv.Value.ExpiresAt)
            {
                expired ??= new();
                expired.Add(kv.Key);
            }
        }
        if (expired is null) return;
        foreach (var k in expired) _tokens.Remove(k);
    }

    public sealed record TokenInfo(string Token, DateTimeOffset ExpiresAt);

    private sealed record Entry(string UserSid, DateTimeOffset ExpiresAt);
}
