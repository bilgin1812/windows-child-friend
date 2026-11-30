using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Contracts;

namespace ParentConfig.App;

public partial class MainWindow : Window
{
    private readonly IpcClient _ipc;
    private readonly DispatcherTimer _refreshTimer;
    private ConfigResult? _config;
    private SummaryResult? _summary;
    private GetActiveSessionsResult? _sessions;
    private WeekSummaryResult? _weekSummary;

    public MainWindow(IpcClient ipc)
    {
        InitializeComponent();
        _ipc = ipc;

        // Taille initiale adaptée à l'écran — jamais plus grand que la WorkArea.
        var wa = SystemParameters.WorkArea;
        Width = Math.Min(1280, Math.Max(MinWidth, wa.Width * 0.9));
        Height = Math.Min(900, Math.Max(MinHeight, wa.Height * 0.9));

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _refreshTimer.Tick += async (_, _) => await RefreshAsync();
        Loaded += async (_, _) =>
        {
            await LoadConfigAsync();
            await RefreshAsync();
            _refreshTimer.Start();
        };
        Closed += (_, _) => _refreshTimer.Stop();
    }

    // Auto-refresh tick : ne touche PAS Apps ni Rules pour ne pas écraser la
    // saisie en cours de l'utilisateur. Met à jour Vue d'ensemble + statut service.
    private async Task RefreshAsync()
    {
        try
        {
            _summary = await _ipc.SendTypedAsync<SummaryResult>(
                IpcMessageTypes.GetSummary, new GetSummaryPayload(null, SummaryPeriod.Today));
            _sessions = await _ipc.SendTypedAsync<GetActiveSessionsResult>(
                IpcMessageTypes.GetActiveSessions, new GetActiveSessionsPayload());
            RenderOverview();
            SetServiceStatus(true);
            StatusText.Text = $"Mis à jour à {DateTime.Now:HH:mm:ss}";
        }
        catch (Exception ex)
        {
            SetServiceStatus(false);
            StatusText.Text = $"Service indisponible : {ex.Message}";
        }
    }

    // Charge/recharge la config complete : enfants, règles, catégories apps, historique 7 jours.
    // Appelé à l'ouverture, après save de règle, après add child, ou via Recharger.
    private async Task LoadConfigAsync()
    {
        try
        {
            StatusText.Text = "Chargement de la configuration…";
            _config = await _ipc.SendTypedAsync<ConfigResult>(IpcMessageTypes.GetConfig, null);
            _weekSummary = await _ipc.SendTypedAsync<WeekSummaryResult>(
                IpcMessageTypes.GetWeekSummary, new GetWeekSummaryPayload(null));
            RenderApps();
            RenderRules();
            RenderHistory();
            SetServiceStatus(true);
            StatusText.Text = $"Configuration chargée à {DateTime.Now:HH:mm:ss}";
        }
        catch (Exception ex)
        {
            SetServiceStatus(false);
            StatusText.Text = $"Service indisponible : {ex.Message}";
        }
    }

    private void RenderHistory()
    {
        HistoryPanel.Children.Clear();
        if (_weekSummary is null || _weekSummary.Children.Count == 0)
        {
            HistoryPanel.Children.Add(new TextBlock
            {
                Text = "Pas encore de données d'historique.",
                Foreground = Brushes.Gray,
                FontSize = 13,
            });
            return;
        }
        foreach (var child in _weekSummary.Children)
        {
            HistoryPanel.Children.Add(BuildHistoryCard(child));
        }
    }

    private static Border BuildHistoryCard(WeekChildSummary child)
    {
        var card = new StackPanel();
        card.Children.Add(new TextBlock
        {
            Text = child.DisplayName,
            FontSize = 16, FontWeight = FontWeights.SemiBold,
        });

        var grid = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        for (var i = 0; i < 7; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var maxValue = Math.Max(1, child.Days.Max(d => Math.Max(d.MinutesConsumed, d.MinutesLimit)));
        var dayLabels = new[] { "Dim", "Lun", "Mar", "Mer", "Jeu", "Ven", "Sam" };

        for (var i = 0; i < child.Days.Count; i++)
        {
            var day = child.Days[i];
            var col = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };

            var barHeight = 120.0;
            var fillRatio = Math.Clamp((double)day.MinutesConsumed / maxValue, 0.02, 1.0);
            var limitRatio = day.MinutesLimit > 0 ? Math.Clamp((double)day.MinutesLimit / maxValue, 0.0, 1.0) : 0;
            var over = day.MinutesLimit > 0 && day.MinutesConsumed > day.MinutesLimit;

            var barContainer = new Grid { Width = 32, Height = barHeight, Margin = new Thickness(0, 0, 0, 6) };

            // Fond
            barContainer.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xec, 0xef, 0xf4)),
                CornerRadius = new CornerRadius(4),
                Height = barHeight,
                VerticalAlignment = VerticalAlignment.Bottom,
            });

            // Barre consommation
            var fillColor = over
                ? Color.FromRgb(0xd1, 0x34, 0x38)
                : (day.MinutesLimit > 0 && day.MinutesConsumed > day.MinutesLimit * 0.8
                    ? Color.FromRgb(0xf4, 0xa5, 0x3a)
                    : Color.FromRgb(0x2a, 0xa1, 0x4a));
            barContainer.Children.Add(new Border
            {
                Background = new SolidColorBrush(fillColor),
                CornerRadius = new CornerRadius(4),
                Height = barHeight * fillRatio,
                VerticalAlignment = VerticalAlignment.Bottom,
            });

            // Trait limite (si limite > 0)
            if (limitRatio > 0)
            {
                barContainer.Children.Add(new Border
                {
                    Background = Brushes.Transparent,
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0x5f, 0x63, 0x68)),
                    BorderThickness = new Thickness(0, 0, 0, 2),
                    Height = barHeight * limitRatio,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(-4, 0, -4, 0),
                });
            }

            col.Children.Add(barContainer);
            var dow = (int)day.Date.DayOfWeek;
            col.Children.Add(new TextBlock
            {
                Text = dayLabels[dow],
                FontSize = 11, Foreground = Brushes.Gray,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            col.Children.Add(new TextBlock
            {
                Text = day.MinutesLimit > 0 ? $"{day.MinutesConsumed} / {day.MinutesLimit}" : $"{day.MinutesConsumed}",
                FontSize = 11, FontWeight = FontWeights.SemiBold,
                Foreground = over ? Brushes.OrangeRed : Brushes.Black,
                HorizontalAlignment = HorizontalAlignment.Center,
            });

            Grid.SetColumn(col, i);
            grid.Children.Add(col);
        }

        card.Children.Add(grid);

        return new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(20, 16, 20, 16),
            Margin = new Thickness(0, 0, 0, 12),
            Child = card,
        };
    }

    private void SetServiceStatus(bool ok)
    {
        ServiceStatusDot.Fill = ok
            ? new SolidColorBrush(Color.FromRgb(0x2a, 0xa1, 0x4a))   // vert
            : new SolidColorBrush(Color.FromRgb(0xd1, 0x34, 0x38));  // rouge
        ServiceStatusText.Text = ok ? "Service connecté" : "Service déconnecté";
    }

    private async void OnManualReloadClick(object sender, RoutedEventArgs e)
    {
        await LoadConfigAsync();
        await RefreshAsync();
    }

    private async void OnGrantBonusClick(string userSid, string displayName, int minutes)
    {
        try
        {
            StatusText.Text = $"Bonus de {minutes} min pour {displayName}…";
            var resp = await _ipc.SendAsync(
                IpcMessageTypes.GrantBonus,
                new GrantBonusPayload(userSid, minutes, "Bonus accordé par le parent"));
            StatusText.Text = resp.Ok
                ? $"+{minutes} min accordés à {displayName}."
                : $"Erreur : {resp.Message}";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Erreur bonus : {ex.Message}";
        }
    }

    private async void OnHomeworkModeClick(string userSid, string displayName, int durationMinutes)
    {
        try
        {
            StatusText.Text = $"Mode devoirs {durationMinutes} min pour {displayName}…";
            var resp = await _ipc.SendAsync(
                IpcMessageTypes.SetHomeworkMode,
                new SetHomeworkModePayload(userSid, durationMinutes));
            StatusText.Text = resp.Ok
                ? $"Mode devoirs activé pour {displayName} pendant {durationMinutes} min."
                : $"Erreur : {resp.Message}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Erreur mode devoirs : {ex.Message}";
        }
    }

    private async void OnForcePauseClick(string userSid, string displayName)
    {
        try
        {
            StatusText.Text = $"Envoi de la demande pour {displayName}…";
            var resp = await _ipc.SendAsync(
                IpcMessageTypes.ForcePause,
                new ForcePausePayload(userSid, $"Pause demandée par le parent pour {displayName}"));
            if (resp.Ok)
            {
                StatusText.Text = $"Pause demandée pour {displayName}.";
            }
            else
            {
                StatusText.Text = resp.Code switch
                {
                    ResultCode.UnknownSession => $"{displayName} n'est pas connecté en ce moment.",
                    _ => resp.Message ?? "Erreur inconnue.",
                };
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Erreur : {ex.Message}";
        }
    }

    private void RenderOverview()
    {
        OverviewPanel.Children.Clear();
        if (_summary is null) return;

        if (_summary.Children.Count == 0)
        {
            var emptyStack = new StackPanel();
            emptyStack.Children.Add(new TextBlock
            {
                Text = "Aucun enfant enregistre pour l instant.",
                FontSize = 16, FontWeight = FontWeights.SemiBold,
            });
            emptyStack.Children.Add(new TextBlock
            {
                Text = "Va dans l onglet Regles et clique sur + Ajouter un enfant pour commencer. Ca enregistre un compte Windows local de ce PC comme compte enfant suivi.",
                Foreground = Brushes.Gray, FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0),
            });
            OverviewPanel.Children.Add(new Border
            {
                Background = Brushes.White,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(24),
                Child = emptyStack,
            });
            return;
        }

        foreach (var child in _summary.Children)
        {
            OverviewPanel.Children.Add(BuildChildCard(child));
        }

        if (_sessions is not null && _sessions.Sessions.Count > 0)
        {
            var sessionsHeader = new TextBlock
            {
                Text = "Sessions actives",
                FontSize = 14, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 24, 0, 8),
            };
            OverviewPanel.Children.Add(sessionsHeader);
            foreach (var s in _sessions.Sessions)
            {
                OverviewPanel.Children.Add(new TextBlock
                {
                    Text = $"• {s.DisplayName} — session {s.SessionId} — en ligne depuis {s.MinutesInSession} min",
                    Foreground = s.IsOnline ? Brushes.Black : Brushes.Gray,
                    Margin = new Thickness(0, 2, 0, 2),
                });
            }
        }
    }

    private Border BuildChildCard(SummaryChild child)
    {
        var limit = child.MinutesLimit > 0 ? child.MinutesLimit : 60;
        var percent = Math.Clamp(child.MinutesConsumed * 100.0 / Math.Max(1, limit), 0, 100);

        var headerRow = new Grid();
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var header = new TextBlock
        {
            Text = child.DisplayName,
            FontSize = 18, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(header, 0);
        headerRow.Children.Add(header);

        var sid = child.UserSid;
        var display = child.DisplayName;

        var buttonsRow = new StackPanel { Orientation = Orientation.Horizontal };

        var bonusBtn = new Button
        {
            Content = "⏰ +15 min",
            Padding = new Thickness(10, 6, 10, 6),
            Background = new SolidColorBrush(Color.FromRgb(0xe6, 0xf4, 0xea)),
            Foreground = new SolidColorBrush(Color.FromRgb(0x1e, 0x8e, 0x3e)),
            BorderThickness = new Thickness(0),
            FontSize = 12,
            Margin = new Thickness(0, 0, 6, 0),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = "Ajoute 15 min de bonus pour aujourd'hui",
        };
        bonusBtn.Click += (_, _) => OnGrantBonusClick(sid, display, 15);
        buttonsRow.Children.Add(bonusBtn);

        var homeworkBtn = new Button
        {
            Content = "📚 Mode devoirs 30 min",
            Padding = new Thickness(10, 6, 10, 6),
            Background = new SolidColorBrush(Color.FromRgb(0xe6, 0xf1, 0xfc)),
            Foreground = new SolidColorBrush(Color.FromRgb(0x0, 0x67, 0xc0)),
            BorderThickness = new Thickness(0),
            FontSize = 12,
            Margin = new Thickness(0, 0, 6, 0),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = "Suspend l'enforcement 30 min pour laisser l'enfant faire ses devoirs",
        };
        homeworkBtn.Click += (_, _) => OnHomeworkModeClick(sid, display, 30);
        buttonsRow.Children.Add(homeworkBtn);

        var pauseBtn = new Button
        {
            Content = "⏸ Couper",
            Padding = new Thickness(10, 6, 10, 6),
            Background = new SolidColorBrush(Color.FromRgb(0xff, 0xf4, 0xe5)),
            Foreground = new SolidColorBrush(Color.FromRgb(0xc5, 0x54, 0x0b)),
            BorderThickness = new Thickness(0),
            FontSize = 12,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = "Coupe immédiatement la session de cet enfant",
        };
        pauseBtn.Click += (_, _) => OnForcePauseClick(sid, display);
        buttonsRow.Children.Add(pauseBtn);

        Grid.SetColumn(buttonsRow, 1);
        headerRow.Children.Add(buttonsRow);
        var consumed = new TextBlock
        {
            Text = $"Consommé : {child.MinutesConsumed} / {limit} min ({percent:F0} %)",
            FontSize = 13, Foreground = Brushes.Gray,
            Margin = new Thickness(0, 4, 0, 8),
        };
        var bar = new ProgressBar
        {
            Minimum = 0, Maximum = limit > 0 ? limit : 1,
            Value = child.MinutesConsumed,
            Height = 10,
            Foreground = percent >= 100
                ? Brushes.OrangeRed
                : (percent >= 80 ? Brushes.Orange : new SolidColorBrush(Color.FromRgb(0, 103, 192))),
        };

        var apps = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        apps.Children.Add(new TextBlock
        {
            Text = "Top applications aujourd'hui",
            FontWeight = FontWeights.SemiBold, FontSize = 13, Margin = new Thickness(0, 0, 0, 4),
        });
        foreach (var row in child.Apps.Take(8))
        {
            var isCounted = row.Type == AppTypeKind.Game || row.Type == AppTypeKind.Browser;
            var typeLabel = row.Type switch
            {
                AppTypeKind.Game => "Jeu",
                AppTypeKind.Browser => "Navigateur",
                AppTypeKind.Other => "Autre",
                _ => "non classée",
            };
            apps.Children.Add(new TextBlock
            {
                Text = $"• {row.ExecutableName} — {row.MinutesConsumed} min [{typeLabel}]",
                FontSize = 12,
                Foreground = isCounted ? Brushes.Black : Brushes.Gray,
                Margin = new Thickness(0, 2, 0, 2),
            });
        }

        var stack = new StackPanel();
        stack.Children.Add(headerRow);
        stack.Children.Add(consumed);
        stack.Children.Add(bar);
        stack.Children.Add(apps);

        return new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 0, 12),
            Child = stack,
        };
    }

    private void RenderApps()
    {
        AppsList.Items.Clear();
        if (_config is null) return;
        var observed = _config.ObservedApps ?? new List<ObservedAppRecord>();
        foreach (var child in _config.Children)
        {
            // Union des apps déjà catégorisées + celles vues dans foreground_event
            // (7 derniers jours). Un exe sans catégorie apparaît en NotCounted —
            // le parent n'a qu'à ouvrir le combo pour le classer.
            var categorized = _config.AppCategories
                .Where(c => string.Equals(c.UserSid, child.UserSid, StringComparison.OrdinalIgnoreCase))
                .ToDictionary(c => c.ExecutableName, c => c.Type, StringComparer.OrdinalIgnoreCase);

            var observedForChild = observed
                .Where(o => string.Equals(o.UserSid, child.UserSid, StringComparison.OrdinalIgnoreCase))
                .Select(o => o.ExecutableName);

            foreach (var exe in categorized.Keys.Concat(observedForChild)
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var type = categorized.TryGetValue(exe, out var t) ? t : AppTypeKind.NotCounted;
                AppsList.Items.Add(new AppCategoryViewModel
                {
                    UserSid = child.DisplayName,
                    ExecutableName = exe,
                    Type = type,
                    OriginalUserSid = child.UserSid,
                });
            }
        }
    }

    private async void OnCategoryChanged(object sender, RoutedEventArgs e)
    {
        // Partie C: le combo lie SelectedIndex à TypeIndex du view-model, qui mappe
        // 1:1 sur l'enum (0=NotCounted, 1=Game, 2=Browser, 3=Other).
        if (sender is not ComboBox { Tag: AppCategoryViewModel vm }) return;
        try
        {
            var typeLabel = vm.Type switch
            {
                AppTypeKind.Game => "jeu",
                AppTypeKind.Browser => "navigateur",
                AppTypeKind.Other => "autre (hors budget)",
                _ => "non comptée",
            };
            StatusText.Text = $"Mise à jour de {vm.ExecutableName}…";
            await _ipc.SendAsync(IpcMessageTypes.UpsertAppCategory,
                new UpsertAppCategoryPayload(new AppCategoryRecord(vm.OriginalUserSid, vm.ExecutableName, vm.Type)));
            StatusText.Text = $"« {vm.ExecutableName} » classée {typeLabel} pour {vm.UserSid}.";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Erreur : {ex.Message}";
        }
    }

    private void RenderRules()
    {
        RulesPanel.Children.Clear();
        if (_config is null) return;

        var kidsWithRules = _config.Children
            .GroupJoin(_config.Rules, c => c.UserSid, r => r.UserSid, (c, rs) => (Child: c, Rules: rs.ToList()))
            .ToList();

        foreach (var (child, rules) in kidsWithRules)
        {
            RulesPanel.Children.Add(BuildRuleCard(child, rules.FirstOrDefault()));
        }

        if (kidsWithRules.Count == 0)
        {
            RulesPanel.Children.Add(new TextBlock
            {
                Text = "Aucun enfant enregistre pour l instant. Clique sur + Ajouter un enfant ci-dessus. L enfant doit deja avoir son compte Windows local sur ce PC.",
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brushes.Gray,
                FontSize = 13,
            });
        }
    }

    private async void OnAddChild(object sender, RoutedEventArgs e)
    {
        var dialog = new AddChildDialog(_ipc) { Owner = this };
        var ok = dialog.ShowDialog();
        if (ok == true)
        {
            StatusText.Text = "Enfant ajoute.";
            await LoadConfigAsync();
            await RefreshAsync();
        }
    }

    private Border BuildRuleCard(ChildRecord child, RuleRecord? rule)
    {
        var editor = new RuleEditor(_ipc, child, rule);
        editor.Saved += async (_, _) => { await LoadConfigAsync(); await RefreshAsync(); };

        var stack = new StackPanel();
        // Bouton Supprimer en haut à droite de la carte (Partie A).
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 4) };
        var deleteBtn = new Button
        {
            Content = "🗑 Supprimer l'enfant",
            Padding = new Thickness(10, 6, 10, 6),
            Background = new SolidColorBrush(Color.FromRgb(0xfd, 0xec, 0xee)),
            Foreground = new SolidColorBrush(Color.FromRgb(0xd1, 0x34, 0x38)),
            BorderThickness = new Thickness(0),
            FontSize = 12,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = "Supprime cet enfant du suivi. Le compte Windows n'est pas touché.",
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        deleteBtn.Click += async (_, _) => await OnDeleteChildAsync(child);
        DockPanel.SetDock(deleteBtn, Dock.Right);
        header.Children.Add(deleteBtn);
        // Spacer pour aligner avec l'en-tête du RuleEditor sans dédoubler le nom.
        header.Children.Add(new TextBlock());
        stack.Children.Add(header);
        stack.Children.Add(editor);

        return new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 0, 12),
            Child = stack,
        };
    }

    private async Task OnDeleteChildAsync(ChildRecord child)
    {
        var confirm = MessageBox.Show(
            this,
            $"Supprimer définitivement {child.DisplayName} du suivi ?\n\n" +
            "Toutes les règles, l'historique, les catégories d'apps et les bonus sont effacés.\n" +
            "Le compte Windows local n'est PAS touché.",
            "Supprimer un enfant",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning,
            MessageBoxResult.Cancel);
        if (confirm != MessageBoxResult.OK) return;
        try
        {
            StatusText.Text = $"Suppression de {child.DisplayName}…";
            var resp = await _ipc.SendAsync(
                IpcMessageTypes.DeleteChild,
                new DeleteChildPayload(child.UserSid));
            if (!resp.Ok)
            {
                StatusText.Text = $"Erreur : {resp.Message}";
                return;
            }
            StatusText.Text = $"{child.DisplayName} supprimé du suivi.";
            await LoadConfigAsync();
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Erreur suppression : {ex.Message}";
        }
    }

    private sealed class AppCategoryViewModel : INotifyPropertyChanged
    {
        private AppTypeKind _type;
        public string UserSid { get; set; } = string.Empty;
        public string OriginalUserSid { get; set; } = string.Empty;
        public string ExecutableName { get; set; } = string.Empty;
        public AppTypeKind Type
        {
            get => _type;
            set
            {
                if (_type == value) return;
                _type = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(TypeIndex));
            }
        }
        // Le ComboBox XAML lie SelectedIndex à TypeIndex. L'ordre des items dans
        // le XAML respecte l'ordre numérique de AppTypeKind.
        public int TypeIndex
        {
            get => (int)_type;
            set
            {
                var clamped = Math.Clamp(value, 0, 3);
                if ((int)_type == clamped) return;
                _type = (AppTypeKind)clamped;
                OnPropertyChanged();
                OnPropertyChanged(nameof(Type));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
