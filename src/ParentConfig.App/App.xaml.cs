using System.Windows;

namespace ParentConfig.App;

public partial class App : Application
{
    private IpcClient? _ipc;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _ipc = new IpcClient();

        try
        {
            // Attente connexion service (idempotent). Si le service n'est pas là,
            // on affiche quand même la fenêtre de login qui affichera l'erreur.
            await _ipc.SendAsync(Contracts.IpcMessageTypes.GetHealth, null);
        }
        catch
        {
            // ignore — géré dans la fenêtre
        }

        var login = new LoginWindow(_ipc);
        var ok = login.ShowDialog();
        if (ok != true || !login.Authenticated)
        {
            Shutdown();
            return;
        }

        var main = new MainWindow(_ipc);
        main.Closed += (_, _) => Shutdown();
        main.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _ipc?.DisposeAsync().AsTask().Wait(1000); } catch { /* ignore */ }
        base.OnExit(e);
    }
}
