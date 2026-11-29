using System.Windows;
using Contracts;

namespace ParentConfig.App;

public partial class LoginWindow : Window
{
    private readonly IpcClient _ipc;
    private bool _firstRun;

    public LoginWindow(IpcClient ipc)
    {
        InitializeComponent();
        _ipc = ipc;
        Loaded += OnLoaded;
    }

    public bool Authenticated { get; private set; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        var config = await _ipc.SendTypedAsync<ConfigResult>(IpcMessageTypes.GetConfig, null);
        _firstRun = config is not null && !config.PinConfigured;
        if (_firstRun)
        {
            PromptText.Text = "Première utilisation — choisis un PIN (au moins 4 chiffres).";
            SubmitButton.Content = "Créer le PIN";
        }
    }

    private async void OnSubmit(object sender, RoutedEventArgs e)
    {
        var pin = PinBox.Password;
        ErrorText.Text = string.Empty;
        if (string.IsNullOrWhiteSpace(pin) || pin.Length < 4)
        {
            ErrorText.Text = "Le PIN doit faire au moins 4 caractères.";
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
                ResultCode.Unauthorized => resp.Message ?? "Accès refusé.",
                _ => resp.Message ?? "Erreur inconnue.",
            };
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"Service indisponible : {ex.Message}";
        }
    }
}
