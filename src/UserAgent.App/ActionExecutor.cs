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

    // Shell Windows, process système, apps outil parental: ne jamais fermer.
    // Sinon la barre des tâches/menu Démarrer disparaît et l'enfant croit à une
    // panne (issue #14).
    private static readonly HashSet<string> NeverClose = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "csrss", "winlogon", "sihost", "taskhostw", "svchost",
        "ApplicationFrameHost", "ShellExperienceHost", "StartMenuExperienceHost",
        "SystemSettings", "LockApp", "TextInputHost", "SearchHost", "RuntimeBroker",
        "ParentConfig.App", "UserAgent.App",
    };

    private void CloseAppsNow()
    {
        // Issue #14: safelist + grâce pour sauvegarder, pas de tree-kill.
        var mySession = Process.GetCurrentProcess().SessionId;
        var targets = new List<Process>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.SessionId != mySession) continue;
                if (p.MainWindowHandle == IntPtr.Zero) continue;
                if (NeverClose.Contains(p.ProcessName)) continue;
                targets.Add(p);
            }
            catch { /* ignore access denied etc. */ }
        }

        // 1er passage: demander poliment la fermeture (l'app peut proposer "Enregistrer?").
        foreach (var p in targets) { try { p.CloseMainWindow(); } catch { } }

        // Grâce 10 s pour laisser l'utilisateur sauver son travail. Le countdown
        // d'ACTION_ENFORCE a déjà averti avant.
        Thread.Sleep(TimeSpan.FromSeconds(10));

        // 2e passage: tuer ce qui est encore là, MAIS sans entireProcessTree —
        // éviter d'emporter des processus enfants non concernés par la règle.
        foreach (var p in targets)
        {
            try
            {
                if (!p.HasExited) p.Kill(entireProcessTree: false);
            }
            catch { /* ignore */ }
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
