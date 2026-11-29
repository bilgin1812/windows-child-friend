using System.ComponentModel;
using System.Runtime.InteropServices;

namespace TimeKeeper.Platform.Windows;

// P/Invoke pour wtsapi32.dll et advapi32.dll (AD-15, AD-16).
// Utilisé exclusivement par le Service (Session 0).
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

    [DllImport("wtsapi32.dll", SetLastError = true)]
    public static extern bool WTSQueryUserToken(int sessionId, out IntPtr phToken);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    public static extern bool WTSRegisterSessionNotification(IntPtr hWnd, int dwFlags);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    public static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    public static extern bool WTSDisconnectSession(IntPtr hServer, int sessionId, bool bWait);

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
}
