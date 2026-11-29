using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Contracts;

namespace UserAgent.App;

// AD-3. Pose un SetWinEventHook pour EVENT_SYSTEM_FOREGROUND, mesure la durée de
// chaque session d'application avec horloge monotone, puis flush un ForegroundEvent
// au Service via IPC.
//
// Issues #11 + #12:
//  - Flush PARTIEL périodique (30 s) — un enfant qui reste dans une seule
//    application émet quand même des événements, donc l'enforcement marche.
//  - Buffer persisté (pending-events.jsonl) — un échec IPC ne perd plus le
//    temps mesuré; on retente à chaque heartbeat / flush.
public sealed class ForegroundTracker : IDisposable
{
    private const int PartialFlushSeconds = 30;
    private const int MaxBufferedEvents = 500;

    private readonly IpcClient _ipc;
    private readonly Dispatcher _dispatcher;
    private readonly Action<string> _log;
    private readonly User32Interop.WinEventDelegate _delegate;
    private readonly string _bufferPath;
    private readonly ConcurrentQueue<ForegroundEventPayload> _pending = new();
    private readonly SemaphoreSlim _bufferMutex = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private IntPtr _hook = IntPtr.Zero;
    private Task? _flushTask;

    private string? _currentExe;
    private DateTimeOffset _currentStartUtc;
    private long _currentStartTicks;

    public ForegroundTracker(IpcClient ipc, Dispatcher dispatcher, Action<string> log)
    {
        _ipc = ipc;
        _dispatcher = dispatcher;
        _log = log;
        _delegate = OnForeground;
        _bufferPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "windows-child-friend", "pending-events.jsonl");
    }

    public void Start()
    {
        LoadBufferFromDisk();

        _hook = User32Interop.SetWinEventHook(
            User32Interop.EVENT_SYSTEM_FOREGROUND,
            User32Interop.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _delegate, 0, 0, User32Interop.WINEVENT_OUTOFCONTEXT);
        if (_hook == IntPtr.Zero)
        {
            _log("SetWinEventHook failed");
        }

        _flushTask = Task.Run(() => PeriodicFlushAsync(_cts.Token));
    }

    public void Stop()
    {
        if (_hook != IntPtr.Zero)
        {
            User32Interop.UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
        }
        _cts.Cancel();
        try { _flushTask?.Wait(2000); } catch { /* ignore */ }

        // Dernière tentative : flush le compteur en cours + drain du buffer.
        FlushCurrentIntoBuffer();
        _ = DrainAsync();
    }

    private void OnForeground(IntPtr hook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint thread, uint time)
    {
        var exe = User32Interop.GetExecutableName(hwnd);
        if (string.IsNullOrEmpty(exe)) return;
        if (string.Equals(exe, _currentExe, StringComparison.OrdinalIgnoreCase)) return;

        FlushCurrentIntoBuffer();
        _currentExe = exe;
        _currentStartUtc = DateTimeOffset.UtcNow;
        _currentStartTicks = Environment.TickCount64;
        _ = DrainAsync();
    }

    private async Task PeriodicFlushAsync(CancellationToken ct)
    {
        var timer = new PeriodicTimer(TimeSpan.FromSeconds(PartialFlushSeconds));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                FlushPartialIntoBuffer();
                await DrainAsync();
            }
        }
        catch (OperationCanceledException) { }
        finally { timer.Dispose(); }
    }

    // Flush partiel: l'application est toujours au premier plan, on envoie
    // juste ce qu'on a mesuré depuis le dernier flush et on redémarre le compteur.
    private void FlushPartialIntoBuffer()
    {
        if (_currentExe is null) return;
        var now = Environment.TickCount64;
        var duration = (int)Math.Max(0, (now - _currentStartTicks) / 1000);
        if (duration <= 0) return;

        var exe = _currentExe;
        var start = _currentStartUtc;

        // Avancer le point de départ AVANT la mise en buffer évite le double
        // comptage si un autre flush s'intercale.
        _currentStartUtc = DateTimeOffset.UtcNow;
        _currentStartTicks = now;

        EnqueueAndPersist(new ForegroundEventPayload(exe, start.UtcDateTime, duration));
    }

    // Flush total: l'application change ou la session se termine.
    private void FlushCurrentIntoBuffer()
    {
        if (_currentExe is null) return;
        var duration = (int)Math.Max(0, (Environment.TickCount64 - _currentStartTicks) / 1000);
        var exe = _currentExe;
        var start = _currentStartUtc;
        _currentExe = null;
        if (duration <= 0) return;

        EnqueueAndPersist(new ForegroundEventPayload(exe, start.UtcDateTime, duration));
    }

    private void EnqueueAndPersist(ForegroundEventPayload ev)
    {
        _pending.Enqueue(ev);
        while (_pending.Count > MaxBufferedEvents)
        {
            if (_pending.TryDequeue(out var dropped))
            {
                _log($"Buffer overflow: dropped {dropped.ExecutableName} {dropped.DurationSeconds}s");
            }
        }
        PersistBuffer();
    }

    private async Task DrainAsync()
    {
        while (_pending.TryPeek(out var ev))
        {
            try
            {
                var resp = await _ipc.SendAsync(
                    IpcMessageTypes.ForegroundEvent,
                    ev,
                    CancellationToken.None).ConfigureAwait(false);
                if (!resp.Ok) break;
                _pending.TryDequeue(out _);
            }
            catch (Exception ex)
            {
                _log($"Flush foreground failed, keeping in buffer: {ex.Message}");
                break;
            }
        }
        PersistBuffer();
    }

    private void PersistBuffer()
    {
        _bufferMutex.Wait();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_bufferPath)!);
            var tmp = _bufferPath + ".tmp";
            using (var writer = new StreamWriter(tmp, append: false))
            {
                foreach (var ev in _pending.ToArray())
                {
                    writer.WriteLine(JsonSerializer.Serialize(ev, IpcClient.Json));
                }
            }
            File.Move(tmp, _bufferPath, overwrite: true);
        }
        catch (Exception ex)
        {
            _log($"Buffer persist failed: {ex.Message}");
        }
        finally
        {
            _bufferMutex.Release();
        }
    }

    private void LoadBufferFromDisk()
    {
        try
        {
            if (!File.Exists(_bufferPath)) return;
            foreach (var line in File.ReadAllLines(_bufferPath))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var ev = JsonSerializer.Deserialize<ForegroundEventPayload>(line, IpcClient.Json);
                if (ev is not null) _pending.Enqueue(ev);
            }
            if (!_pending.IsEmpty)
            {
                _log($"Resumed {_pending.Count} pending foreground events from buffer");
            }
        }
        catch (Exception ex)
        {
            _log($"Buffer load failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        Stop();
        _cts.Dispose();
        _bufferMutex.Dispose();
    }
}
