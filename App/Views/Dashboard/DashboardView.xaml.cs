// =============================================================================
//  DashboardView.xaml.cs — Orquestrador do Dashboard (refatorado)
// =============================================================================
// Responsabilidade deste arquivo: montar o layout raiz e coordenar os
// sub-builders. NENHUMA lógica de cor, badge ou mapeamento de domínio aqui.
//
// Estrutura de arquivos do namespace:
//   Theme/
//     AppTheme.cs          — paleta de cores
//   Helpers/
//     IncidentDisplayMappers.cs  — mapeamento domínio → exibição (puro)
//   Components/
//     UiFactory.cs               — primitivos de UI reutilizáveis
//     TableColumnFactory.cs      — definição de colunas da tabela
//   Sections/
//     IncidentRowBuilder.cs      — construção de linha da tabela
//     DetailPanelBuilder.cs      — painel lateral de detalhes
//   DashboardView.xaml.cs        — ← você está aqui (orquestrador)
// =============================================================================

using D365Assistant.Core.Models.Incident;
using D365Assistant.Core.Services;
using D365Assistant.ViewModels;
using D365Assistant.Views.Dashboard.Components;
using D365Assistant.Views.Dashboard.Helpers;
using D365Assistant.Views.Dashboard.Sections;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace D365Assistant.Views;

public partial class DashboardView : Page
{
    // ── Dependencies ──────────────────────────────────────────────────────────
    private readonly DashboardViewModel _vm;
    private readonly MainWindow _mainWindow;

    // ── UI refs ───────────────────────────────────────────────────────────────
    private StackPanel? _tableBody;
    private Border? _detailPanel;
    private StackPanel? _detailContent;
    private TextBlock? _totalTb;
    private TextBlock? _pageTb;
    private TextBlock? _lastUpdTb;
    private Border? _hdrBorder;

    // ── Filters state ─────────────────────────────────────────────────────────
    private TextBox? _searchBox;
    private Action<string>? _setStatusFilter;
    private Action<string>? _setPriFilter;
    private Func<string?>? _getSort;

    // ── Row selection state ───────────────────────────────────────────────────
    private IncidentSnapshot? _selected;
    private readonly Dictionary<string, Border> _rowMap = [];

    // ── Tab / pagination state ────────────────────────────────────────────────

    private string _activeTab = TabLabels.All;
    private int _page = 1;

    private const int PageSize = 25;

    // ── Tab labels ────────────────────────────────────────────────────────────
    private static class TabLabels
    {
        public const string All = "Todos os Chamados";
        public const string InProgress = "Em Atendimento";
        public const string Waiting = "Aguardando Cliente";
        public const string ThirdParty = "Aguardando Terceiros";
        public const string Resolved = "Resolvidos";
        public const string Cancelled = "Cancelados";

        public static readonly string[] All_Tabs =
        [
            All, InProgress, Waiting, ThirdParty, Resolved, Cancelled
        ];
    }

    // ── Sub-builders (created after UI is ready) ──────────────────────────────
    private DetailPanelBuilder? _detailBuilder;

    // ══════════════════════════════════════════════════════════════════════════
    //  CONSTRUCTOR
    // ══════════════════════════════════════════════════════════════════════════

    public DashboardView(DashboardViewModel vm, TrackerViewModel trackerVm, MainWindow mainWindow)
    {
        InitializeComponent();
        _vm = vm;
        _mainWindow = mainWindow;

        ((Grid)Content).Children.Add(BuildRoot());

        _detailBuilder = new DetailPanelBuilder(
            onStartTimer: (ticket, title) => mainWindow.QuickStartTimer(ticket, title),
            onClose: _ => CloseDetailPanel(),
            storage: App.Services.GetRequiredService<StorageService>());

        SubscribeToViewModel();
        RenderTable();
    }

    private void SubscribeToViewModel()
    {
        void OnCollectionChanged(object? s, NotifyCollectionChangedEventArgs e)
            => Dispatcher.Invoke(RenderTable);

        void OnPropertyChanged(object? s, PropertyChangedEventArgs e)
            => Dispatcher.Invoke(SyncLastUpdated);

        _vm.Incidents.CollectionChanged += OnCollectionChanged;
        _vm.PropertyChanged += OnPropertyChanged;

        this.Unloaded += (_, _) =>
        {
            _vm.Incidents.CollectionChanged -= OnCollectionChanged;
            _vm.PropertyChanged -= OnPropertyChanged;
        };
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  ROOT LAYOUT
    // ══════════════════════════════════════════════════════════════════════════

    private UIElement BuildRoot()
    {
        // Topo: busca + atualizar; chips de aba, status e prioridade; tabela num painel arredondado.
        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        top.Children.Add(BuildCommandBar());
        top.Children.Add(BuildChips());

        var root = new DockPanel { Margin = new Thickness(32, 12, 32, 24) };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        AddCol(grid, BuildTableArea(), 0);
        AddCol(grid, BuildDetailPanel(), 1);
        root.Children.Add(grid);
        return root;
    }

    private UIElement BuildCommandBar()
    {
        var box = ModernUi.Borderless(null, "Buscar por número, assunto ou cliente", 16);
        _searchBox = box;
        box.TextChanged += (_, _) => { _vm.SearchText = box.Text; _page = 1; };

        _lastUpdTb = ModernUi.Hint(_vm.LastUpdated);
        _lastUpdTb.VerticalAlignment = VerticalAlignment.Center;
        _lastUpdTb.Margin = new Thickness(0, 0, 12, 0);

        var refresh = ModernUi.RoundButton("", "Atualizar chamados", AppTheme.Surface3);
        refresh.Click += (_, _) =>
            App.Services.GetRequiredService<MainViewModel>().RefreshCommand.Execute(null);

        return ModernUi.CommandBar("", box, ModernUi.Row(0, _lastUpdTb, refresh));
    }

    private void SyncLastUpdated()
    {
        if (_lastUpdTb != null) _lastUpdTb.Text = _vm.LastUpdated;
    }

    private UIElement BuildChips()
    {
        var stack = new StackPanel { Margin = new Thickness(6, 12, 0, 0) };

        // Linha 1: abas + ordenação
        var row1 = new DockPanel();
        var sort = new ComboBox
        {
            ItemsSource = new[]
            {
                "Data de Abertura (Mais recente)", "Data de Abertura (Mais antiga)",
                "Status", "Prioridade", "Cliente", "Tempo parado",
            },
            SelectedIndex = 0,
            Width = 230,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Top,
        };
        sort.SelectionChanged += (_, _) => { _page = 1; RenderTable(); };
        _getSort = () => sort.SelectedItem as string;
        DockPanel.SetDock(sort, Dock.Right);
        row1.Children.Add(sort);
        row1.Children.Add(ModernUi.ChipGroup(TabLabels.All_Tabs, 0, i => ActivateTab(TabLabels.All_Tabs[i])));
        stack.Children.Add(row1);

        // Linha 2: status + prioridade + limpar
        string[] statuses = ["Todos", "Em Atendimento", "Aguardando Fila", "Aguard. Cliente", "Impeditivo", "Resolvido", "Cancelado"];
        string[] pris = ["Todas", "Urgente", "Alto", "Normal", "Baixa"];
        var row2 = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var stChips = new WrapPanel { Margin = new Thickness(0, 0, 14, 0) };
        var priChips = new WrapPanel { Margin = new Thickness(0, 0, 14, 0) };

        void PickStatus(int i) { _vm.StatusFilter = statuses[i]; _page = 1; RenderTable(); }
        void PickPri(int i) { _vm.PriFilter = i == 0 ? "Todos" : pris[i]; _page = 1; RenderTable(); }
        _setStatusFilter = v => ModernUi.ChipGroup(statuses, Math.Max(0, Array.IndexOf(statuses, v)), PickStatus, stChips);
        _setPriFilter = v => ModernUi.ChipGroup(pris, Math.Max(0, Array.IndexOf(pris, v)), PickPri, priChips);
        _setStatusFilter("Todos");
        _setPriFilter("Todas");

        var clear = ModernUi.Secondary("Limpar filtros", "");
        clear.Click += (_, _) => ClearFilters();

        row2.Children.Add(stChips);
        row2.Children.Add(priChips);
        row2.Children.Add(clear);
        stack.Children.Add(row2);
        return stack;
    }

    private void ActivateTab(string label)
    {
        _activeTab = label;
        _vm.ActiveTab = label;
        _page = 1;
        RenderTable();
    }

    private void ClearFilters()
    {
        _vm.SearchText = "";
        _vm.PriFilter = "Todos";
        _vm.StatusFilter = "Todos";
        if (_searchBox != null) _searchBox.Text = "";
        _setStatusFilter?.Invoke("Todos");
        _setPriFilter?.Invoke("Todas");
        _page = 1;
        RenderTable();
    }

    // ── Table area ────────────────────────────────────────────────────────────

    private UIElement BuildTableArea()
    {
        var table = new DockPanel();
        var headers = BuildColumnHeaders();
        DockPanel.SetDock(headers, Dock.Top);
        table.Children.Add(headers);
        table.Children.Add(BuildTableBodyScroll());
        var panel = ModernUi.Panel(table, 0);
        panel.ClipToBounds = true;

        var area = new DockPanel();
        var footer = BuildPaginationFooter();
        DockPanel.SetDock(footer, Dock.Bottom);
        area.Children.Add(footer);
        area.Children.Add(panel);
        return area;
    }

    private UIElement BuildColumnHeaders()
    {
        _hdrBorder = new Border
        {
            BorderBrush = AppTheme.Brush(AppTheme.Border),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(0, 4, 0, 0),
        };
        RebuildColumnHeaders();
        return _hdrBorder;
    }

    private void RebuildColumnHeaders()
    {
        if (_hdrBorder == null) return;

        var showSatisfaction = _activeTab == TabLabels.Resolved;
        var g = TableColumnFactory.Create(showSatisfaction);

        AddHeaderCell(g, TableColumnFactory.ColId, "ID");
        AddHeaderCell(g, TableColumnFactory.ColSubject, "Assunto");
        AddHeaderCell(g, TableColumnFactory.ColCustomer, "Cliente");
        AddHeaderCell(g, TableColumnFactory.ColStatus, "Status");
        AddHeaderCell(g, TableColumnFactory.ColPriority, "Prioridade");
        AddHeaderCell(g, TableColumnFactory.ColDate, "Aberto em");
        AddHeaderCell(g, TableColumnFactory.ColSla, "SLA 1º Atend.");
        if (showSatisfaction)
            AddHeaderCell(g, TableColumnFactory.ColSatisf, "Satisfação");

        _hdrBorder.Child = g;
    }

    private static void AddHeaderCell(Grid g, int col, string text)
    {
        // Margens espelham exatamente as das células de dados para alinhamento perfeito
        var margin = col switch
        {
            TableColumnFactory.ColId => new Thickness(16, 9, 12, 9),
            TableColumnFactory.ColSubject => new Thickness(0, 9, 16, 9),
            TableColumnFactory.ColSla => new Thickness(0, 9, 8, 9),
            _ => new Thickness(0, 9, 12, 9),
        };

        var tb = new TextBlock
        {
            Text = text,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.TextMuted),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = margin,
        };
        Grid.SetColumn(tb, col);
        g.Children.Add(tb);
    }

    private UIElement BuildTableBodyScroll()
    {
        var sv = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        _tableBody = new StackPanel();
        sv.Content = _tableBody;
        return sv;
    }

    private UIElement BuildPaginationFooter()
    {
        var bar = new DockPanel { Margin = new Thickness(2, 10, 0, 0) };
        _totalTb = ModernUi.Status();
        _pageTb = ModernUi.Hint("");
        _pageTb.VerticalAlignment = VerticalAlignment.Center;
        _pageTb.Margin = new Thickness(0, 0, 12, 0);

        Button PB(string glyph, string tip)
        {
            var b = ModernUi.RoundButton(glyph, tip, AppTheme.Surface3);
            b.Width = b.Height = 30;
            b.Margin = new Thickness(4, 0, 0, 0);
            return b;
        }
        var bPrev = PB("", "Página anterior"); bPrev.Click += (_, _) => { if (_page > 1) { _page--; RenderTable(); } };
        var bNext = PB("", "Próxima página"); bNext.Click += (_, _) => { _page++; RenderTable(); };

        var right = new StackPanel { Orientation = Orientation.Horizontal, Children = { _pageTb, bPrev, bNext } };
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);
        bar.Children.Add(_totalTb);
        return bar;
    }

    // ── Detail panel ──────────────────────────────────────────────────────────

    private UIElement BuildDetailPanel()
    {
        _detailPanel = new Border
        {
            Width = 380,
            Background = AppTheme.Brush(AppTheme.Surface),
            BorderBrush = AppTheme.Brush(AppTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(4),
            Margin = new Thickness(14, 0, 0, 0),
            Visibility = Visibility.Collapsed,
        };

        var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _detailContent = new StackPanel();
        sv.Content = _detailContent;
        _detailPanel.Child = sv;

        return _detailPanel;
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  RENDER TABLE
    // ══════════════════════════════════════════════════════════════════════════

    private void RenderTable()
    {
        if (_tableBody == null) return;

        _tableBody.Children.Clear();
        _rowMap.Clear();
        RebuildColumnHeaders();

        var (paged, total, pages) = GetPagedIncidents();

        UpdateCounterLabels(total, paged);

        if (total == 0)
        {
            _tableBody.Children.Add(EmptyStateText());
            return;
        }

        var showSatisfaction = _activeTab == TabLabels.Resolved;
        var rowBuilder = new IncidentRowBuilder(
            showSatisfaction: showSatisfaction,
            onSelect: SelectRow,
            contextMenuFactory: BuildContextMenu);

        foreach (var snap in paged)
        {
            var row = rowBuilder.Build(snap);
            _rowMap[snap.TicketNumber] = row;
            _tableBody.Children.Add(row);
        }

        // Restore selection highlight
        if (_selected != null && _rowMap.TryGetValue(_selected.TicketNumber, out var sel))
            sel.Background = AppTheme.Brush(AppTheme.RowSelected);
    }

    /// <summary>Applies sorting, paging and returns the slice.</summary>
    private (List<IncidentSnapshot> paged, int total, int pages) GetPagedIncidents()
    {
        var items = _vm.Incidents.ToList();
        items = ApplySort(items, _getSort?.Invoke());

        var total = items.Count;
        var pages = Math.Max(1, (int)Math.Ceiling(total / (double)PageSize));
        _page = Math.Clamp(_page, 1, pages);

        return (items.Skip((_page - 1) * PageSize).Take(PageSize).ToList(), total, pages);
    }

    private static List<IncidentSnapshot> ApplySort(
        List<IncidentSnapshot> items, string? key) => key switch
        {
            "Prioridade" => items.OrderBy(s => IncidentDisplayMappers.PrioritySortOrder(s.PriorityCode))
                                  .ThenByDescending(s => s.CreatedOn).ToList(),
            "Status" => items.OrderBy(s => IncidentDisplayMappers.StatusSortOrder(s.StatusCode))
                                  .ThenByDescending(s => s.CreatedOn).ToList(),
            "Cliente" => items.OrderBy(s => s.CustomerDisplayName)
                                  .ThenByDescending(s => s.CreatedOn).ToList(),
            "Tempo parado" => items.OrderByDescending(s => s.HoursSinceModified).ToList(),
            "Data de Abertura (Mais antiga)" => items.OrderBy(s => s.CreatedOn).ToList(),
            _ => items.OrderByDescending(s => s.CreatedOn).ToList(),
        };

    private void UpdateCounterLabels(int total, List<IncidentSnapshot> paged)
    {
        var s = total != 1 ? "s" : "";
        if (_totalTb != null)
            _totalTb.Text = $"{total} chamado{s} encontrado{s}";

        if (_pageTb != null)
            _pageTb.Text =
                $"{(_page - 1) * PageSize + 1} - {Math.Min(_page * PageSize, total)} de {total}";
    }

    private static UIElement EmptyStateText()
    {
        var e = ModernUi.EmptyState("", "Nenhum chamado com esses filtros.");
        e.Margin = new Thickness(0, 60, 0, 60);
        return e;
    }

    // ── Row selection ─────────────────────────────────────────────────────────

    private void SelectRow(IncidentSnapshot snap, Border row)
    {
        // Clear previous selection
        foreach (var (_, r) in _rowMap)
        {
            r.Background = AppTheme.Brush(AppTheme.Surface);
            r.Tag = null;
        }

        _selected = snap;
        row.Background = AppTheme.Brush(AppTheme.RowSelected);
        row.Tag = "selected";

        if (_detailPanel == null || _detailContent == null || _detailBuilder == null) return;

        _detailPanel.Visibility = Visibility.Visible;
        _detailContent.Children.Clear();
        _detailBuilder.Populate(_detailContent, snap);
    }

    private void CloseDetailPanel()
    {
        _selected = null;
        foreach (var (_, r) in _rowMap)
        {
            r.Background = AppTheme.Brush(AppTheme.Surface);
            r.Tag = null;
        }
        if (_detailPanel != null) _detailPanel.Visibility = Visibility.Collapsed;
    }

    // ── Context menu ──────────────────────────────────────────────────────────

    private ContextMenu BuildContextMenu(IncidentSnapshot snap)
    {
        var menu = new ContextMenu();

        var mTimer = new MenuItem { Header = $"▶ Timer — {snap.TicketNumber}" };
        mTimer.Click += (_, _) => _mainWindow.QuickStartTimer(snap.TicketNumber, snap.Title);
        menu.Items.Add(mTimer);

        var mAI = new MenuItem { Header = "✦ Analisar com IA" };
        mAI.Click += (_, _) => _mainWindow.OpenAIForTicket(snap.TicketNumber);
        menu.Items.Add(mAI);

        menu.Items.Add(new Separator());

        var mCopy = new MenuItem { Header = "📋 Copiar número" };
        mCopy.Click += (_, _) => Clipboard.SetText(snap.TicketNumber);
        menu.Items.Add(mCopy);

        if (!string.IsNullOrEmpty(snap.BzpUrl))
        {
            var mUrl = new MenuItem { Header = "🔗 Abrir no Dynamics" };
            mUrl.Click += (_, _) =>
                System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(snap.BzpUrl!) { UseShellExecute = true });
            menu.Items.Add(mUrl);
        }

        return menu;
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  LAYOUT HELPERS
    // ══════════════════════════════════════════════════════════════════════════

    private static void AddCol(Grid g, UIElement el, int col)
    {
        Grid.SetColumn(el, col);
        g.Children.Add(el);
    }
}