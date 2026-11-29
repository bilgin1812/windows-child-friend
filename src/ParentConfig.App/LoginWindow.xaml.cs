using System.Windows;
using Contracts;

namespace ParentConfig.App;

public partial class LoginWindow : Window
{
    private readonly IpcClient _ipc;
    private bool _firstRun;
    private bool _serviceReachable;

    public LoginWindow(IpcClient ipc)
    {
        InitializeComponent();
        _ipc = ipc;
        Loaded += OnLoaded;
    }

    public bool Authenticated { get; private set; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var config = await _ipc.SendTypedAsync<ConfigResult>(IpcMessageTypes.GetConfig, null, cts.Token);
            _serviceReachable = true;
            _firstRun = config is not null && !config.PinConfigured;
            if (_firstRun)
            {
                PromptText.Text = "Premiere utilisation - choisis un PIN (au moins 4 chiffres).";
                SubmitButton.Content = "Creer le PIN";
            }
        }
        catch (Exception ex)
        {
            _serviceReachable = false;
            PromptText.Text = "Service non joignable - impossible de valider le PIN";
            ErrorText.Text = $"Erreur : {ex.Message}\n\n" +
                             "Le service Windows 'windows-child-friend TimeKeeper' n'est pas en cours. " +
                             "Verifie avec :\n  Get-Service 'windows-child-friend TimeKeeper'";
            SubmitButton.IsEnabled = false;
            PinBox.IsEnabled = false;
        }
    }

    private async void OnSubmit(object sender, RoutedEventArgs e)
    {
        if (!_serviceReachable) return;

        var pin = PinBox.Password;
        ErrorText.Text = string.Empty;
        if (string.IsNullOrWhiteSpace(pin) || pin.Length < 4)
        {
            ErrorText.Text = "Le PIN doit faire au moins 4 caracteres.";
            return;
        }

        try
        {
            IpcResponse resp = _firstRun
                ? await _ipc.SendAsync(IpcMessageTypes.SetInitialPin, new SetInitialPinPayload(pin))
                : await _ipc.SendAsync(IpcMessageTypes.CheckPin, new CheckPinPayload(pin));

            if (resp.Ok)
            {
                Authenticated = true;
                DialogResult = true;
                Close();
                return;
            }

            ErrorText.Text = resp.Code switch
            {
                ResultCode.PinInvalid => "Code PIN incorrect.",
                ResultCode.PinLockedOut => "Trop de tentatives. Patiente 1 minute.",
                ResultCode.Unauthorized => resp.Message ?? "Acces refuse.",
                _ => resp.Message ?? "Erreur inconnue.",
            };
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"Service indisponible : {ex.Message}";
        }
    }
}
