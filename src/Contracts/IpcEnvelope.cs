namespace Contracts;

// Enveloppe standard pour tout message IPC (AD-7, AD-17).
// Le sender porte l'identité session + SID (AD-16). Payload est le DTO typé
// défini dans Payloads.cs, désérialisé selon Type.
public sealed record IpcEnvelope(
    string Type,
    IpcSender Sender,
    DateTimeOffset Timestamp,
    object? Payload);

public sealed record IpcSender(
    int SessionId,
    string UserSid);

public sealed record IpcResponse(
    bool Ok,
    ResultCode Code,
    string? Message,
    object? Payload);
