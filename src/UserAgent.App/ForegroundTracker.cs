using System.Windows.Threading;
using Contracts;

namespace UserAgent.App;

// AD-3. Pose un SetWinEventHook pour EVENT_SYSTEM_FOREGROUND, mesure la durée de
// chaque session d'application avec horloge monotone, puis flush un ForegroundEvent
// au Service via IPC.
public sealed class ForegroundTracker : IDisposable
{
    private readonly IpcClient _ipc;
    private readonly Dispatcher _dispatcher;
    private readonly Action<string> _log;
    private readonly User32Interop.WinEventDelegate _delegate;
    private IntPtr _hook = IntPtr.Zero;

    private string? _currentExe;
    private DateTimeOffset _currentStartUtc;
    private long _currentStartTicks;

    public ForegroundTracker(IpcClient ipc, Dispatcher dispatcher, Action<string> log)
    {
        _ipc = ipc;
        _dispatcher = dispatcher;
        _log = log;
        _delegate = OnForeground;
    }

    public void Start()
    {
        _hook = User32Interop.SetWinEventHook(
            User32Interop.EVENT_SYSTEM_FOREGROUND,
            User32Interop.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _delegate, 0, 0, User32Interop.WINEVENT_OUTOFCONTEXT);
        if (_hook == IntPtr.Zero)
        {
            _log("SetWinEventHook failed");
        }
    }

    public void Stop()
    {
        if (_hook != IntPtr.Zero)
        {
            User32Interop.UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
        }
        _ = FlushAsync();
    }

    private void OnForeground(IntPtr hook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint thread, uint time)
    {
        var exe = User32Interop.GetExecutableName(hwnd);
        if (string.IsNullOrEmpty(exe)) return;
        if (string.Equals(exe, _currentExe, StringComparison.OrdinalIgnoreCase)) return;

        _ = FlushAsync();
        _currentExe = exe;
        _currentStartUtc = DateTimeOffset.UtcNow;
        _currentStartTicks = Environment.TickCount64;
    }

    private async Task FlushAsync()
    {
        if (_currentExe is null) return;
        var exe = _currentExe;
        var start = _currentStartUtc;
        var duration = (int)Math.Max(0, (Environment.TickCount64 - _currentStartTicks) / 1000);
        _currentExe = null;
        if (duration <= 0) return;

        try
        {
            await _ipc.SendAsync(
                IpcMessageTypes.ForegroundEvent,
                new ForegroundEventPayload(exe, start.UtcDateTime, duration),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log($"Flush foreground failed: {ex.Message}");
        }
    }

    public void Dispose() => Stop();
}
