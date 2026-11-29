using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Contracts;

namespace UserAgent.App;

// AD-9. Exécute les actions ACTION_WARNING / ACTION_ENFORCE in-session.
// Rend un ACTION_ACK au service (via IPC) après exécution.
public sealed class ActionExecutor
{
    private readonly IpcClient _ipc;
    private readonly Dispatcher _dispatcher;
    private readonly Action<string> _log;

    public ActionExecutor(IpcClient ipc, Dispatcher dispatcher, Action<string> log)
    {
        _ipc = ipc;
        _dispatcher = dispatcher;
        _log = log;
    }

    public async Task DispatchAsync(PendingActionRecord action, CancellationToken ct)
    {
        try
        {
            if (string.Equals(action.Kind, "warning", StringComparison.OrdinalIgnoreCase))
            {
                await ShowWarningAsync(action, ct).ConfigureAwait(false);
            }
            else
            {
                await EnforceAsync(action, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _log($"Action dispatch failed: {ex.Message}");
            await SendAckAsync(action.Type, executed: false, ex.Message, ct).ConfigureAwait(false);
        }
    }

    private async Task ShowWarningAsync(PendingActionRecord action, CancellationToken ct)
    {
        await _dispatcher.InvokeAsync(() =>
        {
            var toast = new WarningToastWindow(action.Seconds);
            toast.Show();
        });
        await SendAckAsync(action.Type, executed: true, error: null, ct).ConfigureAwait(false);
    }

    private async Task EnforceAsync(PendingActionRecord action, CancellationToken ct)
    {
        switch (action.Type)
        {
            case EndActionType.LockScreen:
                User32Interop.LockWorkStation();
                await SendAckAsync(action.Type, true, null, ct).ConfigureAwait(false);
                break;

            case EndActionType.Overlay:
                await _dispatcher.InvokeAsync(() =>
                {
                    var overlay = new OverlayWindow(action.Reason);
                    overlay.Show();
                });
                await SendAckAsync(action.Type, true, null, ct).ConfigureAwait(false);
                break;

            case EndActionType.FunMessage:
                // Soft enforcement : fenetre non bloquante. L'enfant peut la fermer.
                // Le service continuera a emettre des ACTION_ENFORCE tant que budget
                // depasse, donc elle reapparaitra naturellement (nagging soft).
                await _dispatcher.InvokeAsync(() =>
                {
                    var fun = new FunMessageWindow(action.Reason);
                    fun.Show();
                });
                await SendAckAsync(action.Type, true, null, ct).ConfigureAwait(false);
                break;

            case EndActionType.CloseApps:
            default:
                // Dispatcher.InvokeAsync(Action) considère la lambda async comme
                // un async void et rend la main dès le premier await — l'ACK
                // partait avant le countdown et le CloseAppsNow (issue #13).
                // On passe par Func<Task> + Unwrap pour attendre le travail réel.
                await _dispatcher.InvokeAsync(new Func<Task>(async () =>
                {
                    var countdown = new CountdownWindow(action.Seconds, action.Reason);
                    countdown.Show();
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, action.Seconds)), ct).ConfigureAwait(true);
                        CloseAppsNow();
                    }
                    finally
                    {
                        countdown.Close();
                    }
                })).Task.Unwrap().ConfigureAwait(false);
                await SendAckAsync(action.Type, true, null, ct).ConfigureAwait(false);
                break;
        }
    }

    private void CloseAppsNow()
    {
        // MVP : ferme toutes les process user avec une MainWindowHandle non nulle,
        // sauf celui-ci et les process système.
        var me = Process.GetCurrentProcess().Id;
        foreach (var p in Process.GetProcesses())
        {
            if (p.Id == me) continue;
            if (p.SessionId != Process.GetCurrentProcess().SessionId) continue;
            try
            {
                if (p.MainWindowHandle == IntPtr.Zero) continue;
                if (!p.CloseMainWindow())
                {
                    p.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // ignore : process déjà parti ou protégé
            }
        }
    }

    private async Task SendAckAsync(EndActionType type, bool executed, string? error, CancellationToken ct)
    {
        try
        {
            await _ipc.SendAsync(
                IpcMessageTypes.ActionAck,
                new ActionAckPayload(type, executed, error),
                ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log($"ACK send failed: {ex.Message}");
        }
    }
}
