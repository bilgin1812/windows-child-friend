namespace Contracts;

// Codes de retour stables sur le canal IPC. Enveloppe { ok, code, message, payload }.
// Voir AD-7, AD-17 du spine.
public enum ResultCode
{
    Ok,
    PinInvalid,
    PinLockedOut,
    Unauthorized,
    UnknownSession,
    UnknownCommand,
    InternalError,
    AdminRequired,
    ParentAuthRequired,
    AgentOnly,
}
