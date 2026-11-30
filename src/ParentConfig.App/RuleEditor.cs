using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Contracts;

namespace ParentConfig.App;

public sealed class RuleEditor : StackPanel
{
    private static readonly string[] DayLabels = { "Dimanche", "Lundi", "Mardi", "Mercredi", "Jeudi", "Vendredi", "Samedi" };

    private readonly IpcClient _ipc;
    private readonly ChildRecord _child;
    private readonly RuleRecord? _rule;

    private readonly TextBox[] _dailyBoxes = new TextBox[7];
    private readonly ComboBox _actionBox = new() { Width = 220 };
    // Partie B: nombre d'affichages du message rigolo. Visible seulement quand
    // l'action est FunMessage — contrôle entier 1..20.
    private readonly TextBox _funRepeatsBox = new() { Width = 60, Padding = new Thickness(6, 4, 6, 4) };
    private readonly StackPanel _funRepeatsRow = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
    private readonly StackPanel _slotsPanel = new() { Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _status = new() { Foreground = Brushes.Gray, FontSize = 11, Margin = new Thickness(0, 8, 0, 0) };

    private readonly List<SlotRow> _slotRows = new();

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

        // --- Limites par jour ---
        Children.Add(new TextBlock
        {
            Text = "Limite quotidienne par jour (en minutes). 0 = aucune limite / jour off.",
            Foreground = Brushes.Gray, FontSize = 12, Margin = new Thickness(0, 12, 0, 6),
        });
        var dailyGrid = new Grid();
        for (var c = 0; c < 2; c++) dailyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dailyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var existingDaily = rule?.DailyLimitsPerDay ?? new List<int>();
        for (var i = 0; i < 7; i++)
        {
            var row = new RowDefinition { Height = GridLength.Auto };
            dailyGrid.RowDefinitions.Add(row);

            var lbl = new TextBlock { Text = DayLabels[i], Width = 90, Margin = new Thickness(0, 4, 8, 4), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(lbl, i); Grid.SetColumn(lbl, 0);
            dailyGrid.Children.Add(lbl);

            var tb = new TextBox
            {
                Width = 70,
                Padding = new Thickness(6, 4, 6, 4),
                Margin = new Thickness(0, 2, 8, 2),
                Text = (i < existingDaily.Count ? existingDaily[i] : 0).ToString(),
            };
            _dailyBoxes[i] = tb;
            Grid.SetRow(tb, i); Grid.SetColumn(tb, 1);
            dailyGrid.Children.Add(tb);

            var hint = new TextBlock
            {
                Text = "min",
                Foreground = Brushes.Gray, FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 4),
            };
            Grid.SetRow(hint, i); Grid.SetColumn(hint, 2);
            dailyGrid.Children.Add(hint);
        }
        Children.Add(dailyGrid);

        // --- Tranches horaires ---
        Children.Add(new TextBlock
        {
            Text = "Plafonds par tranche horaire (anti-session-marathon)",
            FontWeight = FontWeights.SemiBold, FontSize = 13, Margin = new Thickness(0, 20, 0, 4),
        });
        Children.Add(new TextBlock
        {
            Text = "Chaque tranche limite le temps d'écran dans sa fenêtre. Ex. 7h-13h, max 60 min : si l'enfant atteint 60 min avant 13h, il est coupé jusqu'à 13h.",
            Foreground = Brushes.Gray, FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        });
        Children.Add(_slotsPanel);

        var existingSlots = rule?.TimeSlots ?? new List<TimeSlotRecord>();
        foreach (var s in existingSlots)
        {
            AddSlotRow(s.StartHour, s.EndHour, s.MaxMinutes);
        }

        var addSlotBtn = new Button
        {
            Content = "+ Ajouter une tranche",
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x0, 0x67, 0xc0)),
            Foreground = new SolidColorBrush(Color.FromRgb(0x0, 0x67, 0xc0)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        addSlotBtn.Click += (_, _) => AddSlotRow(7, 13, 60);
        Children.Add(addSlotBtn);

        // --- Action en fin de limite ---
        _actionBox.Items.Add("Fermeture gracieuse des apps");
        _actionBox.Items.Add("Verrouillage de la session (lockscreen)");
        _actionBox.Items.Add("Écran plein bloquant (overlay)");
        _actionBox.Items.Add("Message rigolo (sans blocage)");
        _actionBox.SelectedIndex = (int)(rule?.EndAction ?? 0);
        var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 20, 0, 0) };
        actionRow.Children.Add(new TextBlock { Text = "Action en fin de limite ", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        actionRow.Children.Add(_actionBox);
        Children.Add(actionRow);

        // --- Nombre d'affichages du message rigolo (Partie B) ---
        _funRepeatsBox.Text = Math.Clamp(rule?.FunMessageRepeats ?? 3, 1, 20).ToString();
        _funRepeatsRow.Children.Add(new TextBlock
        {
            Text = "Nombre d'affichages du message rigolo ",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        });
        _funRepeatsRow.Children.Add(_funRepeatsBox);
        _funRepeatsRow.Children.Add(new TextBlock
        {
            Text = " (10 s chacun — 2e à +5 min, 3e+ à +3 min)",
            Foreground = Brushes.Gray, FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        });
        Children.Add(_funRepeatsRow);
        _actionBox.SelectionChanged += (_, _) => UpdateFunRepeatsVisibility();
        UpdateFunRepeatsVisibility();

        // --- Save ---
        var saveBtn = new Button
        {
            Content = "Enregistrer",
            Background = new SolidColorBrush(Color.FromRgb(0, 103, 192)),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(16, 8, 16, 8),
            Margin = new Thickness(0, 16, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            FontWeight = FontWeights.SemiBold,
        };
        saveBtn.Click += async (_, _) => await SaveAsync();
        Children.Add(saveBtn);
        Children.Add(_status);
    }

    private void UpdateFunRepeatsVisibility()
    {
        _funRepeatsRow.Visibility = _actionBox.SelectedIndex == (int)EndActionType.FunMessage
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void AddSlotRow(int startHour, int endHour, int maxMinutes)
    {
        var row = new SlotRow(startHour, endHour, maxMinutes);
        _slotRows.Add(row);

        var panel = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var fromLabel = new TextBlock { Text = "De ", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
        Grid.SetColumn(fromLabel, 0);
        panel.Children.Add(fromLabel);

        Grid.SetColumn(row.StartBox, 1);
        panel.Children.Add(row.StartBox);

        var toLabel = new TextBlock { Text = " h   à ", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
        Grid.SetColumn(toLabel, 2);
        panel.Children.Add(toLabel);

        Grid.SetColumn(row.EndBox, 3);
        panel.Children.Add(row.EndBox);

        var maxLabel = new TextBlock { Text = " h   max ", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
        Grid.SetColumn(maxLabel, 4);
        panel.Children.Add(maxLabel);

        Grid.SetColumn(row.MaxBox, 5);
        panel.Children.Add(row.MaxBox);

        var minLabel = new TextBlock { Text = " min ", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
        Grid.SetColumn(minLabel, 6);
        panel.Children.Add(minLabel);

        var delBtn = new Button
        {
            Content = "✕",
            Background = Brushes.White,
            Foreground = new SolidColorBrush(Color.FromRgb(209, 52, 56)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(209, 52, 56)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 4, 8, 4),
            Margin = new Thickness(8, 0, 0, 0),
        };
        delBtn.Click += (_, _) =>
        {
            _slotRows.Remove(row);
            _slotsPanel.Children.Remove(panel);
        };
        Grid.SetColumn(delBtn, 7);
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        panel.Children.Add(delBtn);

        _slotsPanel.Children.Add(panel);
    }

    private async Task SaveAsync()
    {
        _status.Foreground = Brushes.Gray;
        _status.Text = string.Empty;

        var daily = new int[7];
        for (var i = 0; i < 7; i++)
        {
            if (!int.TryParse(_dailyBoxes[i].Text, out var v) || v < 0)
            {
                _status.Foreground = new SolidColorBrush(Color.FromRgb(209, 52, 56));
                _status.Text = $"La limite pour {DayLabels[i]} doit être un entier >= 0.";
                return;
            }
            daily[i] = v;
        }

        var slots = new List<TimeSlotRecord>();
        for (var i = 0; i < _slotRows.Count; i++)
        {
            var r = _slotRows[i];
            if (!int.TryParse(r.StartBox.Text, out var sh) || sh < 0 || sh > 23)
            {
                _status.Foreground = new SolidColorBrush(Color.FromRgb(209, 52, 56));
                _status.Text = $"Tranche {i + 1} : heure de début invalide (0-23).";
                return;
            }
            if (!int.TryParse(r.EndBox.Text, out var eh) || eh <= sh || eh > 24)
            {
                _status.Foreground = new SolidColorBrush(Color.FromRgb(209, 52, 56));
                _status.Text = $"Tranche {i + 1} : heure de fin doit être > début et <= 24.";
                return;
            }
            if (!int.TryParse(r.MaxBox.Text, out var mm) || mm <= 0)
            {
                _status.Foreground = new SolidColorBrush(Color.FromRgb(209, 52, 56));
                _status.Text = $"Tranche {i + 1} : max en minutes doit être > 0.";
                return;
            }
            slots.Add(new TimeSlotRecord(sh, eh, mm));
        }

        var action = (EndActionType)_actionBox.SelectedIndex;

        var funRepeats = 1;
        if (action == EndActionType.FunMessage)
        {
            if (!int.TryParse(_funRepeatsBox.Text, out funRepeats) || funRepeats < 1 || funRepeats > 20)
            {
                _status.Foreground = new SolidColorBrush(Color.FromRgb(209, 52, 56));
                _status.Text = "Nombre d'affichages du message rigolo : entier entre 1 et 20.";
                return;
            }
        }

        var record = new RuleRecord(
            _rule?.RuleId,
            _child.UserSid,
            $"Règle pour {_child.DisplayName}",
            WarningThresholdSeconds: 300,
            DailyLimitsPerDay: daily,
            TimeSlots: slots,
            action,
            FunMessageRepeats: funRepeats);
        try
        {
            await _ipc.SendAsync(IpcMessageTypes.UpsertRule, new UpsertRulePayload(record));
            _status.Foreground = new SolidColorBrush(Color.FromRgb(0, 128, 0));
            _status.Text = "Règle enregistrée.";
            Saved?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _status.Foreground = new SolidColorBrush(Color.FromRgb(209, 52, 56));
            _status.Text = $"Erreur : {ex.Message}";
        }
    }

    private sealed class SlotRow
    {
        public TextBox StartBox { get; }
        public TextBox EndBox { get; }
        public TextBox MaxBox { get; }

        public SlotRow(int startHour, int endHour, int maxMinutes)
        {
            StartBox = new TextBox { Width = 40, Padding = new Thickness(4, 4, 4, 4), Text = startHour.ToString() };
            EndBox = new TextBox { Width = 40, Padding = new Thickness(4, 4, 4, 4), Text = endHour.ToString() };
            MaxBox = new TextBox { Width = 50, Padding = new Thickness(4, 4, 4, 4), Text = maxMinutes.ToString() };
        }
    }
}
