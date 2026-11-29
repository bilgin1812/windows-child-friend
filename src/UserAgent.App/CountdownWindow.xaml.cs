using System.Windows;
using System.Windows.Threading;

namespace UserAgent.App;

public partial class CountdownWindow : Window
{
    private readonly DispatcherTimer _timer;
    private int _remaining;

    public CountdownWindow(int seconds, string reason)
    {
        InitializeComponent();
        _remaining = Math.Max(1, seconds);
        ReasonText.Text = reason;
        CountdownText.Text = _remaining.ToString();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            _remaining--;
            CountdownText.Text = Math.Max(0, _remaining).ToString();
            if (_remaining <= 0)
            {
                _timer.Stop();
            }
        };
        _timer.Start();
    }
}
