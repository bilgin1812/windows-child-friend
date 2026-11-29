using System.Windows;
using System.Windows.Threading;

namespace ParentConfig.App;

public partial class App : Application
{
    private IpcClient? _ipc;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        _ipc = new IpcClient();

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

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            $"Erreur inattendue:\n\n{e.Exception}",
            "windows-child-friend - ParentConfig",
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            $"Erreur fatale (AppDomain):\n\n{e.ExceptionObject}",
            "windows-child-friend - ParentConfig",
            MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        e.SetObserved();
        Dispatcher.Invoke(() =>
            MessageBox.Show(
                $"Erreur asynchrone non observee:\n\n{e.Exception}",
                "windows-child-friend - ParentConfig",
                MessageBoxButton.OK, MessageBoxImage.Warning));
    }
}
