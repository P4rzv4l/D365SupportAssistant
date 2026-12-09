// =============================================================================
//  FlowsPanelBuilder.cs — Painel do Analisador de Fluxos (aba dentro de Tools)
// =============================================================================

using D365Assistant.Core.Models.Flows;
using D365Assistant.ViewModels;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using D365Assistant.Views;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using WpfBorder = System.Windows.Controls.Border;

namespace D365Assistant.Views.Flows.Sections;

public sealed class FlowsPanelBuilder
{
    private readonly FlowsViewModel _vm;

    private StackPanel? _tableBody;
    private TextBlock? _totalTb;
    private TextBlock? _statusTb;
    private FlowDetailPanel? _detail;

    private WorkflowItem? _selected;
    private readonly Dictionary<string, WpfBorder> _rowMap = [];

    public FlowsPanelBuilder(FlowsViewModel vm)
    {
        _vm = vm;
        _vm.Items.CollectionChanged += (_, _) =>
            Application.Current.Dispatcher.Invoke(RenderTable);
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(_vm.StatusText) or nameof(_vm.IsBusy)
                               or nameof(_vm.TotalCount) or nameof(_vm.StatusColor))
                Application.Current.Dispatcher.Invoke(UpdateStatusBar);
        };
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  BUILD
    // ══════════════════════════════════════════════════════════════════════════

    public UIElement Build()
    {
        _detail = new FlowDetailPanel(onClose: CloseDetail, connectedUrl: _vm.ConnectedUrl);

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.Children.Add(ModernUi.Page(_vm, BuildResults(), BuildSearchBar(), BuildTypeRow()));
        Grid.SetColumn(_detail.Root, 1);
        root.Children.Add(_detail.Root);
        return root;
    }

    // ── Busca ─────────────────────────────────────────────────────────────────

    private UIElement BuildSearchBar()
    {
        void Run() => _ = _vm.FetchAsync();
        var url = ModernUi.Borderless(nameof(_vm.EnvironmentUrl), "URL do ambiente, ex.: https://org.crm.dynamics.com", 16, Run);

        var go = ModernUi.RoundButton("", "Buscar fluxos (Enter)");
        go.Click += async (_, _) => await _vm.FetchAsync();
        go.SetBinding(UIElement.IsEnabledProperty, ToolsUiFactory.Bind(nameof(_vm.IsBusy), converter: new InverseBoolConverter()));
        var clear = ModernUi.RoundButton("", "Limpar resultados", AppTheme.Surface3);
        clear.Margin = new Thickness(0, 0, 8, 0);
        clear.Click += (_, _) =>
        {
            _vm.ClearResultsCommand.Execute(null);
            _tableBody?.Children.Clear();
            _rowMap.Clear();
            _detail?.Hide();
            UpdateStatusBar();
        };
        return ModernUi.CommandBar("", url, ModernUi.Row(0, clear, go));
    }

    private UIElement BuildTypeRow()
    {
        var options = FlowsViewModel.TypeOptions;
        var chips = ModernUi.ChipGroup(options.Select(o => o.Label).ToList(), Math.Max(0, options.ToList().IndexOf(_vm.SelectedType!)),
            i => _vm.SelectedType = options[i]);
        var label = ModernUi.Hint("Tipo", 12);
        label.Margin = new Thickness(0, 0, 10, 6);
        DockPanel.SetDock(label, Dock.Left);
        return new DockPanel { Margin = new Thickness(6, 12, 0, 0), Children = { label, chips } };
    }

    // ── Resultados ────────────────────────────────────────────────────────────

    private UIElement BuildResults()
    {
        var dock = new DockPanel();

        _statusTb = ModernUi.Status();
        _totalTb = new TextBlock { FontSize = 13, Foreground = AppTheme.Brush(AppTheme.Text), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var export = ModernUi.Secondary("Exportar JSON", "");
        export.Click += (_, _) => _vm.ExportJsonCommand.Execute(null);
        var header = ModernUi.Header(ModernUi.Row(0, _totalTb, _statusTb), export);
        DockPanel.SetDock(header, Dock.Top); dock.Children.Add(header);
        var busy = ModernUi.BusyBar(nameof(_vm.IsBusy));
        DockPanel.SetDock(busy, Dock.Top); dock.Children.Add(busy);

        var filters = BuildFilters();
        filters.SetBinding(UIElement.VisibilityProperty, ToolsUiFactory.Bind(nameof(_vm.HasResults), converter: new BoolToVisibilityConverter()));
        DockPanel.SetDock(filters, Dock.Top); dock.Children.Add(filters);

        var stats = BuildStats();
        stats.SetBinding(UIElement.VisibilityProperty, ToolsUiFactory.Bind(nameof(_vm.HasResults), converter: new BoolToVisibilityConverter()));
        DockPanel.SetDock(stats, Dock.Top); dock.Children.Add(stats);

        dock.Children.Add(BuildTableBody());
        return dock;
    }

    /// <summary>Dois termos (E/OU), situação, ordem e "só HTTPS" — tudo filtra localmente.</summary>
    private FrameworkElement BuildFilters()
    {
        TextBox Term(string ph, Action<string> set)
        {
            var t = ModernUi.Borderless(null, ph, 12.5);
            t.Width = 150;
            t.TextChanged += (_, _) => set(t.Text);
            return t;
        }
        var t1 = Term("Termo 1...", v => _vm.SearchTerm1 = v);
        var t2 = Term("Termo 2...", v => _vm.SearchTerm2 = v);
        var andOr = ModernUi.Chip("E");
        andOr.IsChecked = true;
        andOr.ToolTip = "Alternar E / OU entre os termos";
        andOr.Margin = new Thickness(8, 0, 8, 0);
        andOr.Click += (_, _) => { _vm.SearchAnd = !_vm.SearchAnd; andOr.Content = _vm.SearchAnd ? "E" : "OU"; andOr.IsChecked = true; };
        var search = new WpfBorder
        {
            Background = AppTheme.Brush(AppTheme.Surface),
            BorderBrush = AppTheme.Brush(AppTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 2, 6, 2),
            Margin = new Thickness(0, 0, 12, 6),
            Child = ModernUi.Row(8, ModernUi.Icon("", 11, AppTheme.TextMuted), t1, andOr, t2),
        };

        string[] states = ["Todos", "Ativo", "Inativo"];
        var stateChips = ModernUi.ChipGroup(["Todos", "Ativos", "Inativos"], 0, i => _vm.StatusFilter = states[i]);
        string[] orders = ["A-Z", "Z-A"];
        var orderChips = ModernUi.ChipGroup(orders, 0, i => _vm.SortOrder = orders[i]);
        orderChips.Margin = new Thickness(12, 0, 0, 0);
        var https = ModernUi.Chip("Só HTTPS");
        https.Margin = new Thickness(12, 0, 0, 6);
        https.Visibility = Visibility.Collapsed;
        https.Click += (_, _) => _vm.OnlyHttps = https.IsChecked == true;
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(_vm.HasCloudFlows))
                Application.Current.Dispatcher.Invoke(() => https.Visibility = _vm.HasCloudFlows ? Visibility.Visible : Visibility.Collapsed);
        };
        return new WrapPanel { Margin = new Thickness(0, 0, 0, 8), Children = { search, stateChips, orderChips, https } };
    }

    /// <summary>Contagens por situação e tipo, em pílulas coloridas.</summary>
    private FrameworkElement BuildStats()
    {
        var row = new WrapPanel { Margin = new Thickness(2, 0, 0, 12) };
        void Stat(string label, Func<int> get, Color color)
        {
            var num = new TextBlock { FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(color), Margin = new Thickness(6, 0, 0, 0) };
            _vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(_vm.CountActive) or nameof(_vm.CountInactive) or nameof(_vm.CountCloud)
                                   or nameof(_vm.CountClassic) or nameof(_vm.CountRules))
                    Application.Current.Dispatcher.Invoke(() => num.Text = get().ToString());
            };
            row.Children.Add(new WpfBorder
            {
                Background = AppTheme.AlphaBrush(color, 0x22),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 8, 0),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = label, FontSize = 12, Foreground = AppTheme.Brush(AppTheme.TextSub) }, num } },
            });
        }
        Stat("Ativos", () => _vm.CountActive, AppTheme.Green);
        Stat("Inativos", () => _vm.CountInactive, AppTheme.TextSub);
        Stat("Cloud", () => _vm.CountCloud, AppTheme.Accent);
        Stat("Clássicos", () => _vm.CountClassic, AppTheme.Yellow);
        Stat("Regras", () => _vm.CountRules, AppTheme.Purple);
        return row;
    }

    // ── Table body ────────────────────────────────────────────────────────────

    private UIElement BuildTableBody()
    {
        var sv = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Background = AppTheme.Brush(AppTheme.Bg),
        };
        sv.PreviewMouseWheel += (_, e) =>
        {
            sv.ScrollToVerticalOffset(sv.VerticalOffset - e.Delta / 3.0);
            e.Handled = true;
        };
        _tableBody = new StackPanel();
        _tableBody.Children.Add(Empty("Informe o ambiente e busque: os fluxos, workflows ou regras de negócio aparecem aqui."));
        sv.Content = _tableBody;
        return sv;
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  RENDER
    // ══════════════════════════════════════════════════════════════════════════

    private void RenderTable()
    {
        if (_tableBody == null) return;
        _tableBody.Children.Clear();
        _rowMap.Clear();

        if (_vm.Items.Count == 0)
        {
            _tableBody.Children.Add(Empty(_vm.IsBusy ? "Buscando fluxos..." : "Nenhum fluxo encontrado."));
            UpdateStatusBar();
            return;
        }

        var rowBuilder = new FlowRowBuilder(
            onSelect: SelectRow,
            onCopyId: item => Clipboard.SetText(item.WorkflowId),
            onOpenDynamics: item =>
            {
                var url = $"{_vm.ConnectedUrl}/sfa/workflow/edit.aspx?id={item.WorkflowId}";
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            },
            connectedUrl: _vm.ConnectedUrl);

        foreach (var item in _vm.Items)
        {
            var row = rowBuilder.Build(item);
            _rowMap[item.WorkflowId] = row;
            _tableBody.Children.Add(row);
        }

        if (_selected != null && _rowMap.TryGetValue(_selected.WorkflowId, out var sel))
        {
            sel.Background = AppTheme.Brush(AppTheme.RowSelected);
            sel.Tag = "selected";
        }

        UpdateStatusBar();
    }

    private void SelectRow(WorkflowItem item, WpfBorder row)
    {
        foreach (var (_, r) in _rowMap)
        {
            r.Background = AppTheme.Brush(AppTheme.Surface);
            r.Tag = null;
        }
        _selected = item;
        row.Background = AppTheme.Brush(AppTheme.RowSelected);
        row.Tag = "selected";
        _detail?.Show(item);
    }

    private void CloseDetail()
    {
        _selected = null;
        foreach (var (_, r) in _rowMap)
        {
            r.Background = AppTheme.Brush(AppTheme.Surface);
            r.Tag = null;
        }
        _detail?.Hide();
    }

    private void UpdateStatusBar()
    {
        if (_totalTb != null)
            _totalTb.Text = _vm.HasResults ? $"{_vm.TotalCount} fluxo(s)" : "";

        if (_statusTb == null) return;
        _statusTb.Text = _vm.IsBusy ? "⏳ Buscando..." : _vm.StatusText;
        try
        {
            _statusTb.Foreground = new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString(_vm.StatusColor));
        }
        catch { }
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  HELPERS
    // ══════════════════════════════════════════════════════════════════════════

    private static UIElement Empty(string text)
    {
        var e = ModernUi.EmptyState("", text);
        e.Margin = new Thickness(0, 80, 0, 0);
        return e;
    }

}
