using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace TimeKeeper.Platform.Windows;

// Résout l'identité réelle d'un client connecté au pipe (issue #3).
// NamedPipeServerStream.RunAsClient impersonate le token du client, ce qui nous
// donne SID + nom + rôle admin sans faire confiance au JSON de l'enveloppe.
// GetNamedPipeClientProcessId + ProcessIdToSessionId donnent la session WTS,
// indispensable pour router les ACTION_ENFORCE au bon UserAgent.
internal static class PipeClientIdentity
{
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle Pipe, out uint ClientProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint dwProcessId, out uint pSessionId);

    public static ResolvedClient? TryResolve(NamedPipeServerStream pipe)
    {
        string? sid = null;
        string? name = null;
        var isAdmin = false;

        try
        {
            pipe.RunAsClient(() =>
            {
                using var identity = WindowsIdentity.GetCurrent();
                if (identity.User is null) return;
                sid = identity.User.Value;
                name = identity.Name;
                var principal = new WindowsPrincipal(identity);
                isAdmin = principal.IsInRole(WindowsBuiltInRole.Administrator);
            });
        }
        catch
        {
            return null;
        }

        if (sid is null) return null;

        int sessionId = -1;
        if (GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid)
            && ProcessIdToSessionId(pid, out var wtsSession))
        {
            sessionId = (int)wtsSession;
        }

        return new ResolvedClient(sid, name ?? sid, sessionId, isAdmin);
    }

    public sealed record ResolvedClient(string UserSid, string UserName, int SessionId, bool IsAdministrator);
}

// Contexte d'authentification propagé au dispatcher pour chaque frame IPC.
// Les champs Resolved* viennent du token du pipe (fiables), SuppliedAuthToken
// vient de l'enveloppe JSON (client-controlled).
public sealed record AuthContext(
    string ResolvedUserSid,
    string ResolvedUserName,
    int ResolvedSessionId,
    bool IsAdministrator,
    string? SuppliedAuthToken);
