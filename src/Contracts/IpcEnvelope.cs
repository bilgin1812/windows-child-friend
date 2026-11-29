namespace Contracts;

// Enveloppe standard pour tout message IPC (AD-7, AD-17).
// Le Sender est conservé pour compat wire mais le service l'IGNORE depuis le
// patch sécurité (issue #3): l'identité réelle est résolue depuis le token du
// pipe client. AuthToken (optionnel) est émis par CheckPin et accompagne les
// commandes ParentOnly pour les parents non-admin (issue #2).
public sealed record IpcEnvelope(
    string Type,
    IpcSender Sender,
    DateTimeOffset Timestamp,
    object? Payload,
    string? AuthToken = null);

public sealed record IpcSender(
    int SessionId,
    string UserSid);

public sealed record IpcResponse(
    bool Ok,
    ResultCode Code,
    string? Message,
    object? Payload);
