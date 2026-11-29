using System.Diagnostics;
using System.IO;
using System.Windows;

namespace UserAgent.App;

public partial class App : Application
{
    private Mutex? _instanceMutex;
    private IpcClient? _ipc;
    private ForegroundTracker? _tracker;
    private HeartbeatLoop? _heartbeat;
    private MainWindow? _hiddenWindow;

    private readonly string _logPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "windows-child-friend", "useragent.log");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        Directory.CreateDirectory(Path.GetDirectoryName(_logPath)!);
        Log($"UserAgent starting, session={Process.GetCurrentProcess().SessionId}");

        // AD-15 single-instance par session
        var sessionId = Process.GetCurrentProcess().SessionId;
        var name = $"Local\\windows-child-friend-useragent-{sessionId}";
        _instanceMutex = new Mutex(initiallyOwned: true, name, out var createdNew);
        if (!createdNew)
        {
            Log("Another UserAgent instance detected in this session, exiting");
            Shutdown();
            return;
        }

        _ipc = new IpcClient();
        _hiddenWindow = new MainWindow();
        _hiddenWindow.Show();

        var executor = new ActionExecutor(_ipc, _hiddenWindow.Dispatcher, Log);
        _tracker = new ForegroundTracker(_ipc, _hiddenWindow.Dispatcher, Log);
        _heartbeat = new HeartbeatLoop(_ipc, executor, Log);

        _tracker.Start();
        _heartbeat.Start();

        Log("UserAgent initialized");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _heartbeat?.Dispose();
            _tracker?.Dispose();
            _ipc?.DisposeAsync().AsTask().Wait(1000);
            _instanceMutex?.ReleaseMutex();
            _instanceMutex?.Dispose();
        }
        catch
        {
            // ignore
        }
        base.OnExit(e);
    }

    private void Log(string line)
    {
        try
        {
            File.AppendAllText(_logPath, $"{DateTime.UtcNow:O} {line}{Environment.NewLine}");
        }
        catch { /* ignore */ }
    }
}
