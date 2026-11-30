using System.Windows;
using System.Windows.Threading;

namespace UserAgent.App;

// Soft enforcement : fenêtre non bloquante. Plan Partie B : auto-fermeture
// après 10 s. Le service planifie les répétitions (2e à +5 min, 3e+ à +3 min
// du précédent). L'enfant peut toujours fermer plus tôt via le bouton.
public partial class FunMessageWindow : Window
{
    public static readonly TimeSpan AutoCloseAfter = TimeSpan.FromSeconds(10);

    private readonly DispatcherTimer _autoClose;

    public FunMessageWindow(string reason)
    {
        InitializeComponent();
        if (!string.IsNullOrWhiteSpace(reason))
        {
            ReasonText.Text = reason;
        }
        _autoClose = new DispatcherTimer { Interval = AutoCloseAfter };
        _autoClose.Tick += (_, _) => Close();
        Loaded += (_, _) => _autoClose.Start();
        Closed += (_, _) => _autoClose.Stop();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        _autoClose.Stop();
        Close();
    }
}
