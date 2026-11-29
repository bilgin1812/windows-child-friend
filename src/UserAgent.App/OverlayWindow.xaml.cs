using System.Windows;
using System.Windows.Input;

namespace UserAgent.App;

public partial class OverlayWindow : Window
{
    public OverlayWindow(string reason)
    {
        InitializeComponent();
        ReasonText.Text = reason;
        KeyDown += OnKeyDown;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        // Overlay bloquant : pas de raccourci clavier pour fermer. Seul le parent
        // peut débloquer via le service (en terminant la session ou en levant la
        // règle). Alt+F4 et Esc sont ignorés.
        e.Handled = true;
    }
}
