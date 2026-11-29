using System.Security.Principal;
using System.Windows;
using Contracts;

namespace ParentConfig.App;

public partial class AddChildDialog : Window
{
    private readonly IpcClient _ipc;

    public AddChildDialog(IpcClient ipc)
    {
        InitializeComponent();
        _ipc = ipc;
        Loaded += (_, _) => UserNameBox.Focus();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private async void OnOk(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;
        OkButton.IsEnabled = false;
        try
        {
            var username = UserNameBox.Text?.Trim() ?? string.Empty;
            var displayName = DisplayNameBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(displayName))
            {
                ErrorText.Text = "Remplis les deux champs.";
                return;
            }

            string? userSid;
            try
            {
                userSid = ResolveSid(username);
            }
            catch (System.Security.Principal.IdentityNotMappedException)
            {
                ErrorText.Text = $"Utilisateur Windows '{username}' introuvable sur ce PC.";
                return;
            }
            catch (Exception ex)
            {
                ErrorText.Text = $"Erreur lors de la resolution du SID : {ex.Message}";
                return;
            }

            if (string.IsNullOrEmpty(userSid))
            {
                ErrorText.Text = "Le SID de l utilisateur n a pas pu etre determine.";
                return;
            }

            var resp = await _ipc.SendAsync(
                IpcMessageTypes.AddChild,
                new AddChildPayload(userSid, displayName));
            if (!resp.Ok)
            {
                ErrorText.Text = resp.Message ?? "Le service a refuse l ajout.";
                return;
            }

            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"Erreur : {ex.Message}";
        }
        finally
        {
            OkButton.IsEnabled = true;
        }
    }

    private static string ResolveSid(string username)
    {
        // Resolution locale d un nom d utilisateur Windows en SID.
        // Accepte "username", ".\\username" ou "MACHINE\\username".
        var account = username.Contains('\\')
            ? new NTAccount(username)
            : new NTAccount(Environment.MachineName, username);
        var sid = (SecurityIdentifier)account.Translate(typeof(SecurityIdentifier));
        return sid.Value;
    }
}
