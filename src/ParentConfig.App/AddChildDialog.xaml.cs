using System.Windows;
using System.Windows.Controls;
using Contracts;

namespace ParentConfig.App;

public partial class AddChildDialog : Window
{
    private readonly IpcClient _ipc;

    public AddChildDialog(IpcClient ipc)
    {
        InitializeComponent();
        _ipc = ipc;
        Loaded += (_, _) => PopulateUsers();
        UserComboBox.SelectionChanged += OnUserSelectionChanged;
    }

    private void PopulateUsers()
    {
        try
        {
            var users = LocalUserDiscovery.List();
            UserComboBox.ItemsSource = users;
            if (users.Count == 0)
            {
                ErrorText.Text = "Aucun compte utilisateur local detecte sur ce PC. Verifie dans Parametres > Comptes > Famille et autres.";
                OkButton.IsEnabled = false;
            }
            else
            {
                UserComboBox.SelectedIndex = 0;
            }
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"Erreur enumeration utilisateurs : {ex.Message}";
            OkButton.IsEnabled = false;
        }
    }

    private void OnUserSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (UserComboBox.SelectedItem is LocalUserDiscovery.LocalUser u && string.IsNullOrWhiteSpace(DisplayNameBox.Text))
        {
            DisplayNameBox.Text = u.DisplayName;
        }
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
            if (UserComboBox.SelectedItem is not LocalUserDiscovery.LocalUser u)
            {
                ErrorText.Text = "Choisis un compte utilisateur dans la liste.";
                return;
            }
            var displayName = DisplayNameBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(displayName))
            {
                ErrorText.Text = "Donne un prenom affiche.";
                return;
            }

            var resp = await _ipc.SendAsync(
                IpcMessageTypes.AddChild,
                new AddChildPayload(u.UserSid, displayName));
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
}
