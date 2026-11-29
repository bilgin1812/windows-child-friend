using System.Windows;

namespace UserAgent.App;

// Soft enforcement : fenêtre non bloquante, l'enfant peut la fermer avec le
// bouton ou Alt+F4. Le service re-enverra l'ACTION_ENFORCE tant que le budget
// est dépassé, donc elle reapparaît naturellement (nagging soft).
public partial class FunMessageWindow : Window
{
    public FunMessageWindow(string reason)
    {
        InitializeComponent();
        if (!string.IsNullOrWhiteSpace(reason))
        {
            ReasonText.Text = reason;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
