using Microsoft.Extensions.Logging;

namespace TimeKeeper.Platform.Windows;

// AD-16. Abonnement aux events WTS côté service.
// Note : WTSRegisterSessionNotification requiert un HWND (fenêtre Win32). Dans un
// service SYSTEM, on crée une message-only window (HWND_MESSAGE) et on pompe les
// messages. Implémentation simplifiée pour MVP : on reporte uniquement aux events
// IPC (SessionStarted/SessionEnded) reçus du UserAgent — plus simple et suffisant,
// car l'UserAgent démarre à chaque logon et peut annoncer sa présence immédiatement.
// L'event WTS "LOGOFF" est détecté par absence de heartbeat (Watchdog).
public sealed class SessionNotifications
{
    private readonly ILogger<SessionNotifications> _logger;
    private readonly ActiveSessionsRegistry _registry;

    public SessionNotifications(ILogger<SessionNotifications> logger, ActiveSessionsRegistry registry)
    {
        _logger = logger;
        _registry = registry;
    }

    public void NoteSessionStart(int sessionId, string userSid, DateTimeOffset nowUtc)
    {
        _logger.LogInformation("Session {Sid} started for {Sid1}", sessionId, userSid);
        _registry.MarkOnline(sessionId, userSid, nowUtc);
    }

    public void NoteSessionEnd(int sessionId)
    {
        _logger.LogInformation("Session {Sid} ended", sessionId);
        _registry.MarkOffline(sessionId);
    }
}
