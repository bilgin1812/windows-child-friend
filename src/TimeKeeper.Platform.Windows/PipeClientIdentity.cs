using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace TimeKeeper.Platform.Windows;

// Résout l'identité réelle d'un client connecté au pipe (issue #3).
// Deux chemins:
//  1. NamedPipeServerStream.RunAsClient impersonate le token du client.
//     Requiert SeImpersonatePrivilege (SYSTEM, LocalService, admins).
//  2. Fallback via GetNamedPipeClientProcessId + OpenProcessToken quand le
//     process serveur ne peut pas impersonner (dev mode sous un compte user).
// Les deux retournent SID + nom + rôle admin, et GetNamedPipeClientProcessId
// + ProcessIdToSessionId donnent la session WTS pour router les enforcements.
internal static class PipeClientIdentity
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x00001000;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint TOKEN_DUPLICATE = 0x0002;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle Pipe, out uint ClientProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint dwProcessId, out uint pSessionId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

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
            // Fallback below if impersonation unavailable.
        }

        int sessionId = -1;
        if (GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid))
        {
            if (ProcessIdToSessionId(pid, out var wtsSession))
            {
                sessionId = (int)wtsSession;
            }

            if (sid is null && TryResolveViaProcessToken(pid, out var fbSid, out var fbName, out var fbAdmin))
            {
                sid = fbSid;
                name = fbName;
                isAdmin = fbAdmin;
            }
        }

        if (sid is null) return null;
        return new ResolvedClient(sid, name ?? sid, sessionId, isAdmin);
    }

    private static bool TryResolveViaProcessToken(uint pid, out string sid, out string name, out bool isAdmin)
    {
        sid = string.Empty;
        name = string.Empty;
        isAdmin = false;

        var hProcess = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProcess == IntPtr.Zero) return false;
        try
        {
            if (!OpenProcessToken(hProcess, TOKEN_QUERY | TOKEN_DUPLICATE, out var hToken)) return false;
            try
            {
                using var identity = new WindowsIdentity(hToken);
                if (identity.User is null) return false;
                sid = identity.User.Value;
                name = identity.Name ?? sid;
                var principal = new WindowsPrincipal(identity);
                isAdmin = principal.IsInRole(WindowsBuiltInRole.Administrator);
                return true;
            }
            finally
            {
                CloseHandle(hToken);
            }
        }
        finally
        {
            CloseHandle(hProcess);
        }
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
