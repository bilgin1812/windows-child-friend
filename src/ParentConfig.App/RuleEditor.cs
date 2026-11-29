using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Contracts;

namespace ParentConfig.App;

public sealed class RuleEditor : StackPanel
{
    private static readonly string[] DayLabels = { "Dim", "Lun", "Mar", "Mer", "Jeu", "Ven", "Sam" };

    private readonly IpcClient _ipc;
    private readonly ChildRecord _child;
    private readonly RuleRecord? _rule;

    private readonly TextBox _dailyBox = new() { Width = 80 };
    private readonly TextBox _sessionBox = new() { Width = 80 };
    private readonly ComboBox _actionBox = new() { Width = 180 };
    private readonly CheckBox[] _dayBoxes = new CheckBox[7];
    private readonly TextBlock _status = new() { Foreground = Brushes.Gray, FontSize = 11, Margin = new Thickness(0, 8, 0, 0) };

    public event EventHandler? Saved;

    public RuleEditor(IpcClient ipc, ChildRecord child, RuleRecord? rule)
    {
        _ipc = ipc;
        _child = child;
        _rule = rule;

        Children.Add(new TextBlock
        {
            Text = child.DisplayName,
            FontSize = 18, FontWeight = FontWeights.SemiBold,
        });

        _dailyBox.Text = (rule?.DailyLimitMinutes ?? 60).ToString();
        _sessionBox.Text = (rule?.SessionLimitMinutes ?? 0).ToString();

        var limitGrid = new Grid();
        limitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        limitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        limitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        limitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(new TextBlock { Text = "Quotidien (min)", Margin = new Thickness(0, 8, 8, 0) }, 0);
        Grid.SetColumn(_dailyBox, 1);
        Grid.SetColumn(new TextBlock { Text = "Session continue (min, 0 = pas de limite)", Margin = new Thickness(16, 8, 8, 0) }, 2);
        Grid.SetColumn(_sessionBox, 3);
        limitGrid.Children.Add(new TextBlock { Text = "Quotidien (min)", Margin = new Thickness(0, 8, 8, 0) });
        limitGrid.Children.Add(_dailyBox);
        limitGrid.Children.Add(new TextBlock { Text = "Session continue (min)", Margin = new Thickness(16, 8, 8, 0) });
        limitGrid.Children.Add(_sessionBox);
        Children.Add(limitGrid);

        _actionBox.Items.Add("Fermeture gracieuse des apps");
        _actionBox.Items.Add("Verrouillage de la session (lockscreen)");
        _actionBox.Items.Add("Écran plein bloquant (overlay)");
        _actionBox.SelectedIndex = (int?)rule?.EndAction ?? 0;
        var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        actionRow.Children.Add(new TextBlock { Text = "Action en fin de limite", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        actionRow.Children.Add(_actionBox);
        Children.Add(actionRow);

        var daysMask = rule?.DaysMask ?? "1111111";
        var dayRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        dayRow.Children.Add(new TextBlock { Text = "Jours actifs ", VerticalAlignment = VerticalAlignment.Center });
        for (var i = 0; i < 7; i++)
        {
            var cb = new CheckBox
            {
                Content = DayLabels[i],
                Margin = new Thickness(6, 0, 6, 0),
                IsChecked = i < daysMask.Length && daysMask[i] == '1',
            };
            _dayBoxes[i] = cb;
            dayRow.Children.Add(cb);
        }
        Children.Add(dayRow);

        var saveBtn = new Button
        {
            Content = "Enregistrer",
            Background = new SolidColorBrush(Color.FromRgb(0, 103, 192)),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(16, 8, 16, 8),
            Margin = new Thickness(0, 12, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        saveBtn.Click += async (_, _) => await SaveAsync();
        Children.Add(saveBtn);
        Children.Add(_status);
    }

    private async Task SaveAsync()
    {
        if (!int.TryParse(_dailyBox.Text, out var daily) || daily < 5)
        {
            _status.Text = "La limite quotidienne doit être ≥ 5 min.";
            return;
        }
        if (!int.TryParse(_sessionBox.Text, out var session) || session < 0)
        {
            _status.Text = "La limite de session doit être ≥ 0 (0 = sans limite).";
            return;
        }

        var mask = string.Concat(_dayBoxes.Select(b => b.IsChecked == true ? "1" : "0"));
        var action = (EndActionType)_actionBox.SelectedIndex;

        var record = new RuleRecord(
            _rule?.RuleId, _child.UserSid,
            $"Règle pour {_child.DisplayName}",
            daily, session, 300, mask, action);
        try
        {
            await _ipc.SendAsync(IpcMessageTypes.UpsertRule, new UpsertRulePayload(record));
            _status.Text = "Règle enregistrée.";
            Saved?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _status.Text = $"Erreur : {ex.Message}";
        }
    }
}
