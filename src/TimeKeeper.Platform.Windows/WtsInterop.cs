using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace TimeKeeper.Platform.Windows;

// P/Invoke pour wtsapi32.dll et advapi32.dll (AD-15, AD-16).
// Utilise exclusivement par le Service (Session 0).
internal static class WtsInterop
{
    public const int WTS_CURRENT_SERVER_HANDLE = 0;

    public enum WtsSessionState : int
    {
        WTS_CONSOLE_CONNECT = 0x1,
        WTS_CONSOLE_DISCONNECT = 0x2,
        WTS_REMOTE_CONNECT = 0x3,
        WTS_REMOTE_DISCONNECT = 0x4,
        WTS_SESSION_LOGON = 0x5,
        WTS_SESSION_LOGOFF = 0x6,
        WTS_SESSION_LOCK = 0x7,
        WTS_SESSION_UNLOCK = 0x8,
    }

    public enum WTS_CONNECTSTATE_CLASS
    {
        WTSActive = 0,
        WTSConnected = 1,
        WTSConnectQuery = 2,
        WTSShadow = 3,
        WTSDisconnected = 4,
        WTSIdle = 5,
        WTSListen = 6,
        WTSReset = 7,
        WTSDown = 8,
        WTSInit = 9,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WTS_SESSION_INFO
    {
        public int SessionId;
        [MarshalAs(UnmanagedType.LPStr)] public string pWinStationName;
        public WTS_CONNECTSTATE_CLASS State;
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    public static extern bool WTSQueryUserToken(int sessionId, out IntPtr phToken);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    public static extern bool WTSRegisterSessionNotification(IntPtr hWnd, int dwFlags);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    public static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    public static extern bool WTSDisconnectSession(IntPtr hServer, int sessionId, bool bWait);

    [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
    public static extern bool WTSEnumerateSessions(
        IntPtr hServer, int reserved, int version,
        out IntPtr ppSessionInfo, out int pCount);

    [DllImport("wtsapi32.dll")]
    public static extern void WTSFreeMemory(IntPtr pMemory);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern int WTSGetActiveConsoleSessionId();

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr hObject);

    public const int NOTIFY_FOR_ALL_SESSIONS = 1;

    public static IntPtr OpenUserTokenOrThrow(int sessionId)
    {
        if (!WTSQueryUserToken(sessionId, out var token))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"WTSQueryUserToken failed for session {sessionId}");
        }
        return token;
    }

    // Enumere toutes les sessions Windows actives sur la machine locale.
    public static IReadOnlyList<(int SessionId, WTS_CONNECTSTATE_CLASS State, string Station)> EnumerateSessions()
    {
        var list = new List<(int, WTS_CONNECTSTATE_CLASS, string)>();
        IntPtr pInfo = IntPtr.Zero;
        try
        {
            if (!WTSEnumerateSessions(IntPtr.Zero, 0, 1, out pInfo, out var count))
            {
                return list;
            }
            var size = Marshal.SizeOf<WTS_SESSION_INFO>();
            var current = pInfo;
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<WTS_SESSION_INFO>(current);
                list.Add((info.SessionId, info.State, info.pWinStationName ?? string.Empty));
                current = IntPtr.Add(current, size);
            }
        }
        finally
        {
            if (pInfo != IntPtr.Zero) WTSFreeMemory(pInfo);
        }
        return list;
    }

    // Retourne le SID de l utilisateur connecte a la sessionId donnee, ou null si introuvable.
    public static string? TryGetUserSidForSession(int sessionId)
    {
        IntPtr token = IntPtr.Zero;
        try
        {
            if (!WTSQueryUserToken(sessionId, out token)) return null;
            using var wi = new WindowsIdentity(token);
            return wi.User?.Value;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (token != IntPtr.Zero) CloseHandle(token);
        }
    }
}
