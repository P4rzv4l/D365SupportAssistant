// =============================================================================
//  TrackerView.cs
// =============================================================================

using D365Assistant.Views.Theme;
using D365Assistant.Core.Models;
using D365Assistant.Core.Models.Alerts;
using D365Assistant.Core.Models.Incident;
using D365Assistant.ViewModels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace D365Assistant.Views;


public partial class TrackerView : Page
{
    private readonly TrackerViewModel _vm;
    private readonly TrackerHistoryViewModel _histVm;

    private string _activeTab = "Hoje";
    private StackPanel? _histPanel;
    private TextBlock? _histTotal;
    private TextBlock? _histLabel;
    private readonly Dictionary<string, Button> _tabBtns = [];

    // KPI TextBlocks para atualização dinâmica
    private TextBlock? _kpiFaturavel;
    private TextBlock? _kpiSessoes;
    private TextBlock? _kpiMeta;
    private StackPanel? _timelinePanel;

    // ── Palette ───────────────────────────────────────────────────────────────
    private static readonly Color CBg = AppTheme.Bg;
    private static readonly Color CSurface = AppTheme.Surface;
    private static readonly Color CSurface2 = AppTheme.Surface2;
    private static readonly Color CBorder = AppTheme.Border;
    private static readonly Color CText = AppTheme.Text;
    private static readonly Color CMuted = AppTheme.TextMuted;
    private static readonly Color CAccent = AppTheme.Accent;
    private static readonly Color CGreen = AppTheme.Green;
    private static readonly Color CRed = AppTheme.Red;
    private static readonly Color CBlue = AppTheme.Blue;
    private static readonly Color CYellow = AppTheme.Yellow;

    public TrackerView(TrackerViewModel vm, TrackerHistoryViewModel histVm)
    {
        _vm = vm;
        _histVm = histVm;
        DataContext = _vm;
        Title = "Time Tracker";
        Background = new SolidColorBrush(CBg);

        // ── Root scroll ───────────────────────────────────────────────────────
        var rootSv = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        rootSv.PreviewMouseWheel += (_, e) =>
        {
            rootSv.ScrollToVerticalOffset(rootSv.VerticalOffset - e.Delta / 3.0);
            e.Handled = true;
        };

        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        rootSv.Content = root;

        // ── Page header ───────────────────────────────────────────────────────
        var pageHdr = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        pageHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pageHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.Children.Add(pageHdr);

        var titleStack = new StackPanel();
        pageHdr.Children.Add(titleStack);

        // Export button in header
        var btnExportHdr = new Button
        {
            Content = "⬇  Exportar",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Background = new SolidColorBrush(Color.FromArgb(0x18, 0xA7, 0x8B, 0xFA)),
            Foreground = new SolidColorBrush(CAccent),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xA7, 0x8B, 0xFA)),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Padding = new Thickness(16, 8, 16, 8),
            VerticalAlignment = VerticalAlignment.Center,
        };
        btnExportHdr.MouseEnter += (_, _) => btnExportHdr.Background = new SolidColorBrush(Color.FromArgb(0x30, 0xA7, 0x8B, 0xFA));
        btnExportHdr.MouseLeave += (_, _) => btnExportHdr.Background = new SolidColorBrush(Color.FromArgb(0x18, 0xA7, 0x8B, 0xFA));
        btnExportHdr.Click += (_, _) =>
        {
            _histVm.SelectedPeriod = TrackerHistoryViewModel.PeriodKind.Day;
            _histVm.ReferenceDate = DateTime.Today;
            _histVm.ExportXlsxCommand.Execute(null);
        };
        Grid.SetColumn(btnExportHdr, 1);
        pageHdr.Children.Add(btnExportHdr);

        // ── KPI row ───────────────────────────────────────────────────────────
        root.Children.Add(BuildKpiRow());
        root.Children.Add(new Border { Height = 14 });

        // ── Main area: timer+controls left | timeline right ───────────────────
        var mainGrid = new Grid();
        mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        root.Children.Add(mainGrid);

        var leftCol = new StackPanel();
        Grid.SetColumn(leftCol, 0);
        mainGrid.Children.Add(leftCol);

        leftCol.Children.Add(BuildTimerCard());
        leftCol.Children.Add(new Border { Height = 12 });
        leftCol.Children.Add(BuildControlsCard());

        var rightCol = BuildTimelineCard();
        Grid.SetColumn(rightCol, 2);
        mainGrid.Children.Add(rightCol);

        root.Children.Add(new Border { Height = 14 });

        // ── History card ──────────────────────────────────────────────────────
        root.Children.Add(BuildHistoryCard());

        Content = rootSv;

        _vm.TodayEntries.CollectionChanged += (_, _) => Dispatcher.Invoke(() => { RefreshHistory(); RefreshKpis(); RefreshTimeline(); });
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(_vm.IsRunning) or nameof(_vm.StatusPill))
                Dispatcher.Invoke(SyncTimerCard);
            if (e.PropertyName == nameof(_vm.ActiveDescription))
                Dispatcher.Invoke(RefreshTimeline);
        };
        RefreshHistory();
        RefreshKpis();
        RefreshTimeline();
    }

    // ── KPI Row ───────────────────────────────────────────────────────────────

    private UIElement BuildKpiRow()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Tempo Hoje
        var kpiToday = KpiCard("Tempo Hoje", "0h 00m", CAccent, "⏱");
        var kpiTodayVal = (TextBlock)((StackPanel)((Border)kpiToday).Child).Children[2];
        kpiTodayVal.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("DayTotal") { Source = _vm });
        Grid.SetColumn(kpiToday, 0);
        grid.Children.Add(kpiToday);

        // Tempo Faturável (calculado de TodayEntries – excluindo is_active)
        var kpiFat = KpiCard("Tempo Registrado", "—", CGreen, "✓");
        _kpiFaturavel = (TextBlock)((StackPanel)((Border)kpiFat).Child).Children[2];
        Grid.SetColumn(kpiFat, 2);
        grid.Children.Add(kpiFat);

        // Sessões hoje
        var kpiSess = KpiCard("Sessões Hoje", "0", CBlue, "#");
        _kpiSessoes = (TextBlock)((StackPanel)((Border)kpiSess).Child).Children[2];
        Grid.SetColumn(kpiSess, 4);
        grid.Children.Add(kpiSess);

        // Meta diária (8h)
        var kpiMeta = KpiCard("Meta (8h)", "0%", CYellow, "◎");
        _kpiMeta = (TextBlock)((StackPanel)((Border)kpiMeta).Child).Children[2];
        Grid.SetColumn(kpiMeta, 6);
        grid.Children.Add(kpiMeta);

        return grid;
    }

    private void RefreshKpis()
    {
        var entries = _vm.TodayEntries.ToList();
        var finishedSecs = entries.Where(e => !e.IsActive).Sum(e => e.Seconds);
        var totalSecs = entries.Sum(e => e.Seconds);
        var sessoes = entries.Count;

        if (_kpiFaturavel != null)
        {
            var ts = TimeSpan.FromSeconds(finishedSecs);
            _kpiFaturavel.Text = finishedSecs == 0 ? "—"
                : ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}h {ts.Minutes:D2}m"
                : $"{ts.Minutes}m {ts.Seconds:D2}s";
        }
        if (_kpiSessoes != null)
            _kpiSessoes.Text = sessoes.ToString();
        if (_kpiMeta != null)
        {
            var pct = Math.Min(100, (int)Math.Round(totalSecs / (8.0 * 3600) * 100));
            _kpiMeta.Text = $"{pct}%";
            _kpiMeta.Foreground = new SolidColorBrush(pct >= 100 ? CGreen : pct >= 50 ? CYellow : CRed);
        }
    }

    private Border KpiCard(string label, string value, Color accent, string icon)
    {
        var card = new Border
        {
            Background = new SolidColorBrush(CSurface),
            BorderBrush = new SolidColorBrush(CBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18, 14, 18, 14),
        };
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = icon,
            FontSize = 18,
            Foreground = new SolidColorBrush(Color.FromArgb(0xCC, accent.R, accent.G, accent.B)),
            Margin = new Thickness(0, 0, 0, 6),
        });
        stack.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(CMuted),
            Margin = new Thickness(0, 0, 0, 4),
        });
        stack.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = 22,
            FontFamily = new FontFamily("Consolas"),
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(accent),
        });
        card.Child = stack;
        return card;
    }

    // ── Timer Card ────────────────────────────────────────────────────────────

    private Border? _timerCard;
    private TextBlock? _pillText;
    private Border? _pill;
    private TextBlock? _activeDescTb;
    private TextBlock? _sessionStartTb;

    private UIElement BuildTimerCard()
    {
        _timerCard = Card();

        var grid = new Grid { Margin = new Thickness(24, 18, 24, 18) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _timerCard.Child = grid;

        // Left: status pill + timer + active ticket + description
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        // Status pill row
        var pillRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        _pill = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 3, 12, 3),
        };
        _pillText = new TextBlock { FontSize = 10, FontWeight = FontWeights.Bold };
        _pill.Child = _pillText;
        pillRow.Children.Add(_pill);

        _sessionStartTb = new TextBlock
        {
            FontSize = 10,
            Foreground = new SolidColorBrush(CMuted),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
        };
        pillRow.Children.Add(_sessionStartTb);
        left.Children.Add(pillRow);

        // Timer display
        var timerTb = new TextBlock
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 52,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 6),
        };
        timerTb.SetBinding(TextBlock.TextProperty,
            new System.Windows.Data.Binding("TimerDisplay") { Source = _vm });
        timerTb.SetBinding(TextBlock.ForegroundProperty,
            new System.Windows.Data.Binding("TimerColor") { Source = _vm, Converter = new ColorStringToBrushConverter() });
        left.Children.Add(timerTb);

        // Active ticket badge + title
        var activeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        var activeBadge = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x20, 0x58, 0xA6, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x58, 0xA6, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0, 0, 8, 0),
        };
        var activeBadgeTb = new TextBlock
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            Foreground = new SolidColorBrush(CBlue),
        };
        activeBadgeTb.SetBinding(TextBlock.TextProperty,
            new System.Windows.Data.Binding("ActiveTicket") { Source = _vm });
        activeBadge.Child = activeBadgeTb;
        activeRow.Children.Add(activeBadge);
        var activeTitleTb = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(CMuted),
            VerticalAlignment = VerticalAlignment.Center,
        };
        activeTitleTb.SetBinding(TextBlock.TextProperty,
            new System.Windows.Data.Binding("ActiveTitle") { Source = _vm });
        activeRow.Children.Add(activeTitleTb);
        left.Children.Add(activeRow);

        // Active description
        _activeDescTb = new TextBlock
        {
            FontSize = 11,
            Foreground = AppTheme.Brush(AppTheme.TextMuted),
            FontStyle = FontStyles.Italic,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0),
        };
        _activeDescTb.SetBinding(TextBlock.TextProperty,
            new System.Windows.Data.Binding("ActiveDescription") { Source = _vm });
        left.Children.Add(_activeDescTb);

        // Right: today total box
        var right = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x18, 0xA7, 0x8B, 0xFA)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xA7, 0x8B, 0xFA)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(24, 16, 24, 16),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(20, 0, 0, 0),
        };
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);

        var rightStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        rightStack.Children.Add(new TextBlock
        {
            Text = "HOJE",
            FontSize = 9,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromArgb(0x88, 0xA7, 0x8B, 0xFA)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4),
        });
        var dayTotalTb = new TextBlock
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 26,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(CAccent),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        dayTotalTb.SetBinding(TextBlock.TextProperty,
            new System.Windows.Data.Binding("DayTotal") { Source = _vm });
        rightStack.Children.Add(dayTotalTb);

        // Meta progress bar
        var metaBar = new Border
        {
            Background = AppTheme.Brush(AppTheme.Surface2),
            CornerRadius = new CornerRadius(3),
            Height = 4,
            Margin = new Thickness(0, 8, 0, 4),
            Width = 80,
        };
        var metaFill = new Border
        {
            Background = new SolidColorBrush(CAccent),
            CornerRadius = new CornerRadius(3),
            Height = 4,
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 0,
        };
        var metaGrid = new Grid();
        metaGrid.Children.Add(metaBar);
        metaGrid.Children.Add(metaFill);
        rightStack.Children.Add(metaGrid);

        var metaLabelTb = new TextBlock
        {
            FontSize = 9,
            Foreground = new SolidColorBrush(CMuted),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        rightStack.Children.Add(metaLabelTb);

        right.Child = rightStack;

        // update meta bar when DayTotal changes
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(_vm.DayTotal))
            {
                var entries = _vm.TodayEntries.ToList();
                var totalSec = entries.Sum(x => x.Seconds);
                var pct = Math.Min(1.0, totalSec / (8.0 * 3600));
                metaFill.Width = 80 * pct;
                metaLabelTb.Text = $"{(int)(pct * 100)}% da meta";
                metaLabelTb.Foreground = new SolidColorBrush(pct >= 1.0 ? CGreen : CMuted);
            }
            if (e.PropertyName == nameof(_vm.ActiveTicket))
                Dispatcher.Invoke(UpdateSessionStart);
        };

        SyncTimerCard();
        UpdateSessionStart();
        return _timerCard;
    }

    private void UpdateSessionStart()
    {
        if (_sessionStartTb == null) return;
        if (string.IsNullOrEmpty(_vm.ActiveTicket))
        {
            _sessionStartTb.Text = "";
            return;
        }
        var active = _vm.TodayEntries.FirstOrDefault(e => e.IsActive);
        _sessionStartTb.Text = active != null ? $"desde {active.Start:HH:mm}" : "";
    }

    private void SyncTimerCard()
    {
        if (_pill == null || _pillText == null) return;
        var color = _vm.IsRunning ? CGreen
                  : _vm.StatusPill == "PAUSADO" ? CYellow
                  : AppTheme.TextMuted;
        _pill.Background = new SolidColorBrush(Color.FromArgb(0x25, color.R, color.G, color.B));
        _pill.BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, color.R, color.G, color.B));
        _pill.BorderThickness = new Thickness(1);
        _pillText.Foreground = new SolidColorBrush(color);
        _pillText.Text = _vm.StatusPill;
    }

    // ── Controls Card ─────────────────────────────────────────────────────────

    private UIElement BuildControlsCard()
    {
        var card = Card();
        var stack = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        card.Child = stack;

        // Row 1: Chamado + Descrição inline
        var fieldsGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        fieldsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        fieldsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        fieldsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        stack.Children.Add(fieldsGrid);

        // Chamado field
        var chamadoStack = new StackPanel();
        chamadoStack.Children.Add(new TextBlock
        {
            Text = "CHAMADO",
            FontSize = 9,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(CMuted),
            Margin = new Thickness(0, 0, 0, 4),
        });
        var ticketInput = new TextBox
        {
            Background = new SolidColorBrush(CBg),
            Foreground = new SolidColorBrush(CText),
            BorderBrush = new SolidColorBrush(CBorder),
            BorderThickness = new Thickness(1),
            FontSize = 13,
            FontFamily = new FontFamily("Consolas"),
            Padding = new Thickness(10, 8, 10, 8),
            CaretBrush = new SolidColorBrush(CAccent),
        };
        ticketInput.SetBinding(TextBox.TextProperty, new System.Windows.Data.Binding("TicketInput")
        {
            Source = _vm,
            Mode = System.Windows.Data.BindingMode.TwoWay,
            UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged,
        });
        ticketInput.KeyDown += (_, e) => { if (e.Key == Key.Enter) _vm.StartCommand.Execute(null); };
        chamadoStack.Children.Add(ticketInput);
        Grid.SetColumn(chamadoStack, 0);
        fieldsGrid.Children.Add(chamadoStack);

        // Descrição field
        var descStack = new StackPanel();
        descStack.Children.Add(new TextBlock
        {
            Text = "DESCRIÇÃO",
            FontSize = 9,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(CMuted),
            Margin = new Thickness(0, 0, 0, 4),
        });
        var descInput = new TextBox
        {
            Background = new SolidColorBrush(CBg),
            Foreground = new SolidColorBrush(CText),
            BorderBrush = new SolidColorBrush(CBorder),
            BorderThickness = new Thickness(1),
            FontSize = 12,
            Padding = new Thickness(10, 8, 10, 8),
            CaretBrush = new SolidColorBrush(CAccent),
            MaxLength = 500,
        };
        descInput.SetBinding(TextBox.TextProperty, new System.Windows.Data.Binding("DescriptionInput")
        {
            Source = _vm,
            Mode = System.Windows.Data.BindingMode.TwoWay,
            UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged,
        });
        Grid.SetColumn(descStack, 2);
        descStack.Children.Add(descInput);
        fieldsGrid.Children.Add(descStack);

        // Row 2: Buttons
        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };

        Button ActionBtn(string label, Color fg, Color bg, System.Windows.Input.ICommand cmd)
        {
            var b = new Button
            {
                Content = label,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Background = new SolidColorBrush(Color.FromArgb(0x22, bg.R, bg.G, bg.B)),
                Foreground = new SolidColorBrush(fg),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, bg.R, bg.G, bg.B)),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Padding = new Thickness(18, 9, 18, 9),
                Margin = new Thickness(0, 0, 8, 0),
                Command = cmd,
            };
            b.MouseEnter += (_, _) => b.Background = new SolidColorBrush(Color.FromArgb(0x40, bg.R, bg.G, bg.B));
            b.MouseLeave += (_, _) => b.Background = new SolidColorBrush(Color.FromArgb(0x22, bg.R, bg.G, bg.B));
            return b;
        }

        btnRow.Children.Add(ActionBtn("▶  Iniciar", CGreen, CGreen, _vm.StartCommand));
        btnRow.Children.Add(ActionBtn("⏸  Pausar", CYellow, CYellow, _vm.PauseCommand));
        btnRow.Children.Add(ActionBtn("⇄  Trocar", CAccent, CAccent, _vm.SwitchCommand));
        btnRow.Children.Add(ActionBtn("⏹  Finalizar", CRed, CRed, _vm.StopCommand));
        stack.Children.Add(btnRow);

        // Row 3: Recent tickets chips
        var recentRow = new WrapPanel();
        recentRow.Children.Add(new TextBlock
        {
            Text = "Recentes:",
            FontSize = 10,
            Foreground = new SolidColorBrush(CMuted),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        });

        void RebuildRecents()
        {
            while (recentRow.Children.Count > 1) recentRow.Children.RemoveAt(1);
            foreach (var t in _vm.RecentTickets)
            {
                var chip = new Border
                {
                    Background = new SolidColorBrush(CSurface2),
                    BorderBrush = new SolidColorBrush(CBorder),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(8, 3, 8, 3),
                    Margin = new Thickness(0, 0, 5, 3),
                    Cursor = Cursors.Hand,
                    Child = new TextBlock { Text = t, FontSize = 11, FontFamily = new FontFamily("Consolas"), Foreground = new SolidColorBrush(CBlue) },
                };
                var ticket = t;
                chip.MouseLeftButtonUp += (_, _) => _vm.TicketInput = ticket;
                chip.MouseEnter += (_, _) => chip.Background = AppTheme.Brush(AppTheme.Surface3);
                chip.MouseLeave += (_, _) => chip.Background = new SolidColorBrush(CSurface2);
                recentRow.Children.Add(chip);
            }
        }
        _vm.RecentTickets.CollectionChanged += (_, _) => Dispatcher.Invoke(RebuildRecents);
        RebuildRecents();
        stack.Children.Add(recentRow);

        return card;
    }

    // ── Timeline Card ─────────────────────────────────────────────────────────

    private UIElement BuildTimelineCard()
    {
        var card = Card();
        var dock = new DockPanel();
        card.Child = dock;

        // Header
        var hdr = new Border
        {
            BorderBrush = new SolidColorBrush(CBorder),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Background = new SolidColorBrush(Color.FromArgb(0x40, 0x1A, 0x20, 0x29)),
            CornerRadius = new CornerRadius(10, 10, 0, 0),
            Padding = new Thickness(16, 12, 16, 12),
        };
        hdr.Child = new TextBlock
        {
            Text = "Linha do Tempo — Hoje",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(CText),
        };
        DockPanel.SetDock(hdr, Dock.Top);
        dock.Children.Add(hdr);

        var sv = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 340,
        };
        sv.PreviewMouseWheel += (_, e) =>
        {
            sv.ScrollToVerticalOffset(sv.VerticalOffset - e.Delta / 3.0);
            e.Handled = true;
        };

        _timelinePanel = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };
        sv.Content = _timelinePanel;
        dock.Children.Add(sv);

        return card;
    }

    private void RefreshTimeline()
    {
        if (_timelinePanel == null) return;
        _timelinePanel.Children.Clear();

        var entries = _vm.TodayEntries.ToList().OrderBy(e => e.Start).ToList();
        if (entries.Count == 0)
        {
            _timelinePanel.Children.Add(new TextBlock
            {
                Text = "Nenhuma atividade hoje.",
                FontSize = 11,
                Foreground = new SolidColorBrush(CMuted),
            });
            return;
        }

        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            var isLast = i == entries.Count - 1;

            var itemGrid = new Grid { Margin = new Thickness(0, 0, 0, isLast ? 0 : 12) };
            itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // Dot column with vertical line
            var dotCol = new Grid();
            var lineRect = new System.Windows.Shapes.Rectangle
            {
                Width = 1,
                Fill = new SolidColorBrush(CBorder),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            if (isLast) lineRect.Visibility = Visibility.Hidden;
            dotCol.Children.Add(lineRect);

            Color dotColor = e.IsActive ? CGreen : CAccent;
            var dot = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = new SolidColorBrush(dotColor),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 0, 0),
            };
            dotCol.Children.Add(dot);
            Grid.SetColumn(dotCol, 0);
            itemGrid.Children.Add(dotCol);

            // Content
            var content = new StackPanel { Margin = new Thickness(0, 0, 0, 0) };
            var timeTicket = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2) };
            timeTicket.Children.Add(new TextBlock
            {
                Text = e.Start.ToString("HH:mm"),
                FontSize = 10,
                FontFamily = new FontFamily("Consolas"),
                Foreground = new SolidColorBrush(CMuted),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            timeTicket.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x20, 0x58, 0xA6, 0xFF)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x58, 0xA6, 0xFF)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(5, 1, 5, 1),
                Child = new TextBlock
                {
                    Text = e.TicketId,
                    FontSize = 10,
                    FontFamily = new FontFamily("Consolas"),
                    Foreground = new SolidColorBrush(CBlue),
                },
            });
            if (e.IsActive)
                timeTicket.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0x20, 0x22, 0xC5, 0x5E)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x22, 0xC5, 0x5E)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(5, 1, 5, 1),
                    Margin = new Thickness(4, 0, 0, 0),
                    Child = new TextBlock
                    {
                        Text = "em andamento",
                        FontSize = 9,
                        Foreground = new SolidColorBrush(CGreen),
                    },
                });
            content.Children.Add(timeTicket);

            if (!string.IsNullOrWhiteSpace(e.Description))
                content.Children.Add(new TextBlock
                {
                    Text = e.Description,
                    FontSize = 11,
                    Foreground = AppTheme.Brush(AppTheme.TextSub),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0),
                });
            else if (!string.IsNullOrWhiteSpace(e.Title))
                content.Children.Add(new TextBlock
                {
                    Text = e.Title,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(CMuted),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0),
                });

            var durTs = TimeSpan.FromSeconds(e.Seconds);
            var durFmt = durTs.TotalHours >= 1
                ? $"{(int)durTs.TotalHours}h {durTs.Minutes:D2}m"
                : $"{durTs.Minutes}m {durTs.Seconds:D2}s";
            content.Children.Add(new TextBlock
            {
                Text = durFmt,
                FontSize = 10,
                FontFamily = new FontFamily("Consolas"),
                Foreground = new SolidColorBrush(e.IsActive ? CGreen : CMuted),
                Margin = new Thickness(0, 2, 0, 0),
            });

            Grid.SetColumn(content, 1);
            itemGrid.Children.Add(content);

            _timelinePanel.Children.Add(itemGrid);
        }
    }

    // ── History Card ──────────────────────────────────────────────────────────

    private UIElement BuildHistoryCard()
    {
        var card = Card();
        var dock = new DockPanel();
        card.Child = dock;

        // Header
        var header = new Border
        {
            BorderBrush = new SolidColorBrush(CBorder),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Background = new SolidColorBrush(Color.FromArgb(0x40, 0x1A, 0x20, 0x29)),
            CornerRadius = new CornerRadius(10, 10, 0, 0),
        };
        var headerGrid = new Grid { Margin = new Thickness(16, 0, 16, 0) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Child = headerGrid;

        // Tabs
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        Grid.SetColumn(tabs, 0);
        headerGrid.Children.Add(tabs);

        foreach (var tab in new[] { "Hoje", "Esta Semana", "Este Mês", "Total" })
        {
            var btn = new Button
            {
                Content = tab,
                FontSize = 12,
                FontFamily = new FontFamily("Segoe UI Semibold"),
                Background = Brushes.Transparent,
                Foreground = new SolidColorBrush(CMuted),
                BorderThickness = new Thickness(0, 0, 0, 2),
                BorderBrush = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Padding = new Thickness(14, 10, 14, 10),
            };
            var t = tab;
            btn.Click += (_, _) => { _activeTab = t; HighlightTab(t); RefreshHistory(); };
            _tabBtns[tab] = btn;
            tabs.Children.Add(btn);
        }
        HighlightTab("Hoje");

        // Total (center)
        var centerStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(centerStack, 1);
        headerGrid.Children.Add(centerStack);

        _histLabel = new TextBlock
        {
            FontSize = 11,
            Foreground = new SolidColorBrush(CMuted),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _histTotal = new TextBlock
        {
            FontSize = 13,
            FontFamily = new FontFamily("Consolas"),
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(CAccent),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        centerStack.Children.Add(_histLabel);
        centerStack.Children.Add(_histTotal);

        // Export buttons
        var exportRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(exportRow, 2);
        headerGrid.Children.Add(exportRow);

        var btnXlsx = ExportBtn("⬇ Excel", CGreen);
        btnXlsx.Click += (_, _) =>
        {
            _histVm.SelectedPeriod = _activeTab switch
            {
                "Esta Semana" => TrackerHistoryViewModel.PeriodKind.Week,
                "Este Mês" => TrackerHistoryViewModel.PeriodKind.Month,
                "Total" => TrackerHistoryViewModel.PeriodKind.Year,
                _ => TrackerHistoryViewModel.PeriodKind.Day,
            };
            _histVm.ReferenceDate = DateTime.Today;
            _histVm.ExportXlsxCommand.Execute(null);
        };
        var btnCsv = ExportBtn("⬇ CSV", CBlue);
        btnCsv.Margin = new Thickness(6, 0, 0, 0);
        btnCsv.Click += (_, _) => ExportCsvHoje();

        exportRow.Children.Add(btnXlsx);
        exportRow.Children.Add(btnCsv);

        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);

        var sv = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 480,
        };
        sv.PreviewMouseWheel += (_, e) =>
        {
            sv.ScrollToVerticalOffset(sv.VerticalOffset - e.Delta / 3.0);
            e.Handled = true;
        };

        _histPanel = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };
        sv.Content = _histPanel;
        dock.Children.Add(sv);

        return card;
    }

    // ── Refresh History ───────────────────────────────────────────────────────

    private void RefreshHistory()
    {
        if (_histPanel == null) return;
        _histPanel.Children.Clear();

        List<Core.Models.Time.TimeEntry> entries;
        string label;

        switch (_activeTab)
        {
            case "Esta Semana":
                var dow = (int)DateTime.Today.DayOfWeek;
                var wkMon = DateTime.Today.AddDays(-((dow + 6) % 7));
                entries = _histVm._storage_GetPeriod(wkMon, wkMon.AddDays(6));
                label = $"{wkMon:dd/MM} – {wkMon.AddDays(6):dd/MM}";
                break;
            case "Este Mês":
                var first = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
                entries = _histVm._storage_GetPeriod(first, first.AddMonths(1).AddDays(-1));
                label = DateTime.Today.ToString("MMMM yyyy", new System.Globalization.CultureInfo("pt-BR"));
                break;
            case "Total":
                entries = _histVm._storage_GetAll();
                label = "todos os registros";
                break;
            default:
                entries = _vm.TodayEntries.ToList();
                label = DateTime.Today.ToString("dd/MM/yyyy");
                break;
        }

        if (_histLabel != null) _histLabel.Text = label + "  ·  ";
        var totalSecs = entries.Sum(e => e.Seconds);
        var tsTotal = TimeSpan.FromSeconds(totalSecs);
        if (_histTotal != null)
            _histTotal.Text = totalSecs == 0 ? "—"
                : tsTotal.TotalHours >= 1 ? $"{(int)tsTotal.TotalHours}h {tsTotal.Minutes:D2}m"
                : $"{tsTotal.Minutes}m {tsTotal.Seconds:D2}s";

        if (entries.Count == 0)
        {
            _histPanel.Children.Add(new TextBlock
            {
                Text = "Nenhum registro para este período.",
                FontSize = 12,
                Foreground = new SolidColorBrush(CMuted),
                Margin = new Thickness(0, 8, 0, 0),
            });
            return;
        }

        var byDay = entries.GroupBy(e => e.Start.Date).OrderByDescending(g => g.Key);

        foreach (var dayGroup in byDay)
        {
            var dayDate = dayGroup.Key;
            var daySecs = dayGroup.Sum(e => e.Seconds);
            var dayTs = TimeSpan.FromSeconds(daySecs);
            var dayTotalFmt = dayTs.TotalHours >= 1
                ? $"{(int)dayTs.TotalHours}h {dayTs.Minutes:D2}m"
                : $"{dayTs.Minutes}m {dayTs.Seconds:D2}s";
            var dayLabel = dayDate == DateTime.Today ? "Hoje"
                             : dayDate == DateTime.Today.AddDays(-1) ? "Ontem"
                             : dayDate.ToString("ddd, dd/MM/yyyy", new System.Globalization.CultureInfo("pt-BR"));

            var dayCard = new Border
            {
                Background = new SolidColorBrush(CSurface),
                BorderBrush = new SolidColorBrush(CBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Margin = new Thickness(0, 0, 0, 10),
            };
            var dayStack = new StackPanel();
            dayCard.Child = dayStack;

            // Day header
            var dayHdr = new Border
            {
                Background = AppTheme.Brush(AppTheme.Surface),
                CornerRadius = new CornerRadius(10, 10, 0, 0),
                Padding = new Thickness(14, 10, 14, 10),
            };
            var dayHdrGrid = new Grid();
            dayHdrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dayHdrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            dayHdr.Child = dayHdrGrid;

            var ticketCount = dayGroup.GroupBy(e => e.TicketId).Count();
            var dayLabelFull = $"{dayLabel}  ·  {ticketCount} chamado{(ticketCount != 1 ? "s" : "")}";
            dayHdrGrid.Children.Add(new TextBlock
            {
                Text = dayLabelFull,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(CText),
                VerticalAlignment = VerticalAlignment.Center,
            });
            var dayTotalTb = new TextBlock
            {
                Text = dayTotalFmt,
                FontSize = 12,
                FontFamily = new FontFamily("Consolas"),
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(CAccent),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(dayTotalTb, 1);
            dayHdrGrid.Children.Add(dayTotalTb);
            dayStack.Children.Add(dayHdr);

            dayStack.Children.Add(new System.Windows.Shapes.Rectangle
            {
                Height = 1,
                Fill = new SolidColorBrush(CBorder),
            });

            // Ticket rows
            var ticketGroups = dayGroup
                .GroupBy(e => e.TicketId)
                .Select(g => (
                    Ticket: g.Key,
                    Title: g.FirstOrDefault()?.Title ?? "",
                    Secs: g.Sum(e => e.Seconds),
                    Count: g.Count(),
                    First: g.Min(e => e.Start),
                    Last: g.Max(e => e.End ?? e.Start),
                    Descs: g.Where(e => !string.IsNullOrWhiteSpace(e.Description))
                             .Select(e => e.Description.Trim()).Distinct().ToList()
                ))
                .OrderByDescending(g => g.Secs)
                .ToList();

            var maxTicketSecs = ticketGroups.Max(g => g.Secs);

            for (int i = 0; i < ticketGroups.Count; i++)
            {
                var (ticket, title, secs, count, first, last, descs) = ticketGroups[i];

                var ticketRow = new Border { Padding = new Thickness(14, 10, 14, 10) };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                ticketRow.Child = grid;

                var leftCol = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
                Grid.SetColumn(leftCol, 0);
                grid.Children.Add(leftCol);

                // Ticket badge + title
                var topRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
                topRow.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0x22, 0x58, 0xA6, 0xFF)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x44, 0x58, 0xA6, 0xFF)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(7, 2, 7, 2),
                    Margin = new Thickness(0, 0, 8, 0),
                    Child = new TextBlock
                    {
                        Text = ticket,
                        FontSize = 11,
                        FontFamily = new FontFamily("Consolas"),
                        Foreground = new SolidColorBrush(CBlue),
                    },
                });
                if (!string.IsNullOrWhiteSpace(title))
                    topRow.Children.Add(new TextBlock
                    {
                        Text = title.Length > 50 ? title[..50] + "…" : title,
                        FontSize = 12,
                        Foreground = AppTheme.Brush(AppTheme.TextSub),
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                leftCol.Children.Add(topRow);

                // Meta row: time range + sessions
                var metaRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2) };
                metaRow.Children.Add(new TextBlock
                {
                    Text = $"{first:HH:mm} – {(last == first ? "em andamento" : last.ToString("HH:mm"))}",
                    FontSize = 10,
                    FontFamily = new FontFamily("Consolas"),
                    Foreground = new SolidColorBrush(CMuted),
                });
                if (count > 1)
                    metaRow.Children.Add(new TextBlock
                    {
                        Text = $"  ·  {count} sessões",
                        FontSize = 10,
                        Foreground = new SolidColorBrush(CMuted),
                    });
                leftCol.Children.Add(metaRow);

                // Descriptions
                if (descs.Count > 0)
                {
                    var descText = string.Join(" · ", descs);
                    leftCol.Children.Add(new TextBlock
                    {
                        Text = descText.Length > 140 ? descText[..140] + "…" : descText,
                        FontSize = 10,
                        Foreground = AppTheme.Brush(AppTheme.TextMuted),
                        Margin = new Thickness(0, 2, 0, 4),
                        TextWrapping = TextWrapping.Wrap,
                        FontStyle = FontStyles.Italic,
                    });
                }

                // Progress bar
                var barTrack = new Border
                {
                    Background = AppTheme.Brush(AppTheme.Surface2),
                    CornerRadius = new CornerRadius(3),
                    Height = 3,
                    Margin = new Thickness(0, 4, 0, 0),
                };
                var barFill = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0x99, 0xA7, 0x8B, 0xFA)),
                    CornerRadius = new CornerRadius(3),
                    Height = 3,
                    HorizontalAlignment = HorizontalAlignment.Left,
                };
                var ratio = maxTicketSecs > 0 ? (double)secs / maxTicketSecs : 0;
                barTrack.SizeChanged += (_, ev) => barFill.Width = ev.NewSize.Width * ratio;
                barFill.Loaded += (_, _) => barFill.Width = barTrack.ActualWidth * ratio;
                var barGrid = new Grid();
                barGrid.Children.Add(barTrack);
                barGrid.Children.Add(barFill);
                leftCol.Children.Add(barGrid);

                // Duration
                var tspan = TimeSpan.FromSeconds(secs);
                var fmt = tspan.TotalHours >= 1
                    ? $"{(int)tspan.TotalHours}h {tspan.Minutes:D2}m"
                    : $"{tspan.Minutes}m {tspan.Seconds:D2}s";
                var durTb = new TextBlock
                {
                    Text = fmt,
                    FontSize = 16,
                    FontFamily = new FontFamily("Consolas"),
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(CAccent),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(durTb, 1);
                grid.Children.Add(durTb);

                dayStack.Children.Add(ticketRow);

                if (i < ticketGroups.Count - 1)
                    dayStack.Children.Add(new System.Windows.Shapes.Rectangle
                    {
                        Height = 1,
                        Fill = AppTheme.Brush(AppTheme.Surface2),
                        Margin = new Thickness(14, 0, 14, 0),
                    });
            }

            _histPanel.Children.Add(dayCard);
        }
    }

    // ── CSV Export ────────────────────────────────────────────────────────────

    private void ExportCsvHoje()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"TimeTracker_{DateTime.Today:yyyy-MM-dd}.csv",
            DefaultExt = ".csv",
            Filter = "CSV (*.csv)|*.csv",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        if (dlg.ShowDialog() != true) return;

        var entries = _activeTab switch
        {
            "Esta Semana" => _histVm._storage_GetPeriod(
                                DateTime.Today.AddDays(-(((int)DateTime.Today.DayOfWeek + 6) % 7)),
                                DateTime.Today),
            "Este Mês" => _histVm._storage_GetPeriod(
                                new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1),
                                DateTime.Today),
            "Total" => _histVm._storage_GetAll(),
            _ => _vm.TodayEntries.ToList(),
        };

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("Ticket,Título,Descrição,Início,Fim,Duração (hh:mm:ss)");
        foreach (var e in entries)
        {
            var ts = TimeSpan.FromSeconds(e.Seconds);
            sb.AppendLine(
                $"\"{e.TicketId}\",\"{e.Title.Replace("\"", "\"\"")}\",\"{e.Description.Replace("\"", "\"\"")}\"," +
                $"\"{e.Start:HH:mm:ss}\",\"{e.End?.ToString("HH:mm:ss") ?? ""}\",\"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}\"");
        }
        System.IO.File.WriteAllText(dlg.FileName, sb.ToString(), System.Text.Encoding.UTF8);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static Border Card() => new()
    {
        Background = new SolidColorBrush(CSurface),
        BorderBrush = new SolidColorBrush(CBorder),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
    };

    private static UIElement HSep() => new System.Windows.Shapes.Rectangle
    {
        Height = 1,
        Fill = new SolidColorBrush(CBorder),
        Margin = new Thickness(0, 12, 0, 12),
    };

    private static Button ExportBtn(string label, Color accent) => new()
    {
        Content = label,
        FontSize = 11,
        FontFamily = new FontFamily("Segoe UI Semibold"),
        Background = new SolidColorBrush(Color.FromArgb(0x18, accent.R, accent.G, accent.B)),
        Foreground = new SolidColorBrush(accent),
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, accent.R, accent.G, accent.B)),
        BorderThickness = new Thickness(1),
        Cursor = Cursors.Hand,
        Padding = new Thickness(12, 5, 12, 5),
    };

    private void HighlightTab(string active)
    {
        foreach (var (name, btn) in _tabBtns)
        {
            if (name == active)
            {
                btn.Foreground = new SolidColorBrush(CAccent);
                btn.BorderBrush = new SolidColorBrush(CAccent);
            }
            else
            {
                btn.Foreground = new SolidColorBrush(CMuted);
                btn.BorderBrush = Brushes.Transparent;
            }
        }
    }
}

