namespace Contracts;

// Surface IPC fermée (AD-17). Toute valeur hors de cette liste est rejetée par
// le service avec ResultCode.UnknownCommand. Les clients en C# doivent toujours
// utiliser ces constantes plutôt que des littéraux.
public static class IpcMessageTypes
{
    // Client (ParentConfig) -> Service : config
    public const string SetInitialPin = "SetInitialPin";
    public const string CheckPin = "CheckPin";
    public const string ChangePin = "ChangePin";
    public const string UpsertRule = "UpsertRule";
    public const string DeleteRule = "DeleteRule";
    public const string UpsertAppCategory = "UpsertAppCategory";
    public const string GetConfig = "GetConfig";
    public const string AddChild = "AddChild";
    public const string ForcePause = "ForcePause";

    // Client (ParentConfig) -> Service : état & historique
    public const string GetSummary = "GetSummary";
    public const string GetActiveSessions = "GetActiveSessions";
    public const string GetForegroundHistory = "GetForegroundHistory";
    public const string GetWeekSummary = "GetWeekSummary";
    public const string GrantBonus = "GrantBonus";
    public const string SetHomeworkMode = "SetHomeworkMode";

    // UserAgent -> Service : events
    public const string ForegroundEvent = "ForegroundEvent";
    public const string Ping = "Ping";
    public const string SessionStarted = "SessionStarted";
    public const string SessionEnded = "SessionEnded";

    // Service -> UserAgent : enforcement
    public const string ActionWarning = "ACTION_WARNING";
    public const string ActionEnforce = "ACTION_ENFORCE";
    public const string ActionAck = "ACTION_ACK";

    // Système
    public const string GetHealth = "GetHealth";
}
