using System.Windows;
using System.Windows.Threading;

namespace UserAgent.App;

public partial class WarningToastWindow : Window
{
    private readonly DispatcherTimer _autoHide;

    public WarningToastWindow(int remainingSeconds)
    {
        InitializeComponent();
        var minutes = Math.Max(1, remainingSeconds / 60);
        MessageText.Text = $"Il te reste environ {minutes} min avant la coupure.";

        var workingArea = SystemParameters.WorkArea;
        Left = workingArea.Right - Width - 16;
        Top = workingArea.Bottom - Height - 16;

        _autoHide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _autoHide.Tick += (_, _) => { _autoHide.Stop(); Close(); };
        _autoHide.Start();
    }
}
