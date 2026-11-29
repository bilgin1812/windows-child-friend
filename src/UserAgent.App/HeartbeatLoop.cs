using System.Text.Json;
using System.Windows;
using Contracts;

namespace UserAgent.App;

// AD-15. Boucle de heartbeat (Ping toutes les 5s). La réponse porte les pending
// actions pour cette session (AD-9), que l'on exécute in-session.
public sealed class HeartbeatLoop : IDisposable
{
    private readonly IpcClient _ipc;
    private readonly ActionExecutor _executor;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _cts = new();
    private Task? _task;

    public HeartbeatLoop(IpcClient ipc, ActionExecutor executor, Action<string> log)
    {
        _ipc = ipc;
        _executor = executor;
        _log = log;
    }

    public void Start()
    {
        _task = Task.Run(() => RunAsync(_cts.Token));
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await _ipc.SendAsync(IpcMessageTypes.SessionStarted, new SessionStartedPayload(DateTime.UtcNow), ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log($"SessionStarted failed: {ex.Message}");
        }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var resp = await _ipc.SendAsync(
                    IpcMessageTypes.Ping,
                    new PingPayload(Environment.TickCount64),
                    ct).ConfigureAwait(false);
                if (resp.Ok && resp.Payload is not null)
                {
                    var json = resp.Payload switch
                    {
                        JsonElement el => el.GetRawText(),
                        _ => JsonSerializer.Serialize(resp.Payload, IpcClient.Json),
                    };
                    var ping = JsonSerializer.Deserialize<PingResult>(json, IpcClient.Json);
                    if (ping is not null)
                    {
                        foreach (var action in ping.PendingActions)
                        {
                            await _executor.DispatchAsync(action, ct).ConfigureAwait(false);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _log($"Heartbeat failed: {ex.Message}");
            }

            try { await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _task?.Wait(2000); } catch { /* ignore */ }
        _cts.Dispose();
    }
}
