// =============================================================================
//  TodoView.xaml.cs — Orquestrador do TodoView (refatorado)
// =============================================================================
// Responsabilidade: montar layout raiz e coordenar sub-builders.
// Nenhuma cor hardcoded, nenhum mapeamento de domínio, nenhum badge aqui.
//
// Estrutura:
//   Theme/         → AppTheme.cs         (compartilhado com Dashboard)
//   Helpers/
//     TodoDisplayMappers.cs                     (mapeamento domínio → exibição)
//   Components/
//     TodoUiFactory.cs                          (primitivos de UI)
//     TodoColumnFactory.cs                      (definição de colunas)
//   Sections/
//     TodoRowBuilder.cs                         (linha da tabela)
//     TodoDetailBuilder.cs                      (painel lateral)
//     TodoFormBuilder.cs                        (overlay de formulário)
//   TodoView.xaml.cs                            ← você está aqui
// =============================================================================

using D365Assistant.Core.Models.Todo;
using D365Assistant.ViewModels;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Todo.Components;
using D365Assistant.Views.Todo.Helpers;
using D365Assistant.Views.Todo.Sections;
using D365Assistant.Views.Todo.Sections.Kanban;
using D365Assistant.Views.Tools.Components;
using Microsoft.Toolkit.Uwp.Notifications;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfBorder = System.Windows.Controls.Border;

namespace D365Assistant.Views;

public partial class TodoView : Page
{
    // ── Dependencies ──────────────────────────────────────────────────────────
    private readonly TodoViewModel _vm;

    // ── Sub-builders ──────────────────────────────────────────────────────────
    private TodoFormBuilder? _formBuilder;
    private TodoDetailBuilder? _detailBuilder;

    // ── UI refs ───────────────────────────────────────────────────────────────
    private StackPanel? _tableBody;
    private WpfBorder? _detailPanel;
    private StackPanel? _detailContent;
    private WpfBorder? _formOverlay;
    private TextBlock? _totalTb;
    private TextBlock? _pageTb;

    // ── State ─────────────────────────────────────────────────────────────────
    private TodoItem? _selected;
    private int _page = 1;
    private string _activeTab = TabLabels.Mine;
    private string _statusFilter = "Todos";

    // ── View mode ─────────────────────────────────────────────────────────────
    private enum ViewMode { List, Kanban }
    private ViewMode _viewMode = ViewMode.List;
    private TodoKanbanView? _kanbanView;
    private UIElement? _kanbanRoot;
    private UIElement? _listRoot;
    private Grid? _contentGrid;   // grid col0=table col1=detail
    private Func<string?>? _getPeriod;
    private Func<string?>? _getSort;

    private WrapPanel? _tabChips;
    private WrapPanel? _viewChips;
    private readonly Dictionary<string, WpfBorder> _rowMap = [];

    // ── Tab labels ────────────────────────────────────────────────────────────
    private static class TabLabels
    {
        public const string Mine = "Minhas Tarefas";
        public const string Done = "Tarefas Concluídas";
    }

    // ── Notification timer ────────────────────────────────────────────────────
    private readonly System.Windows.Threading.DispatcherTimer _notifTimer;

    // ══════════════════════════════════════════════════════════════════════════
    //  CONSTRUCTOR
    // ══════════════════════════════════════════════════════════════════════════

    public TodoView(TodoViewModel vm)
    {
        InitializeComponent();
        _vm = vm;

        // Form builder — created first so overlay can be added to root grid
        _formBuilder = new TodoFormBuilder(vm, onClose: CloseForm);

        _detailBuilder = new TodoDetailBuilder(
            onEdit: item => { _vm.OpenEditCommand.Execute(item); ShowForm(item); },
            onToggle: item => { _vm.ToggleCommand.Execute(item); Refresh(); },
            onDelete: item =>
            {
                _vm.DeleteCommand.Execute(item);
                _selected = null;
                if (_detailPanel != null) _detailPanel.Visibility = Visibility.Collapsed;
                Refresh();
            },
            onClose: CloseDetailPanel);

        var rootGrid = (Grid)Content;
        rootGrid.Children.Add(BuildRoot());

        _formOverlay = _formBuilder.Build();
        rootGrid.Children.Add(_formOverlay);

        _notifTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMinutes(5),
        };
        _notifTimer.Tick += (_, _) => CheckNotifications();
        _notifTimer.Start();

        // Sempre recarrega ao entrar na página para garantir dados frescos,
        // mas o guard de Refresh() evita renderizações duplicadas
        _vm.Load();

        SubscribeToViewModel();
        Refresh();
    }

    private void SubscribeToViewModel()
    {
        void OnCollectionChanged(object? s, NotifyCollectionChangedEventArgs e)
            => Dispatcher.Invoke(RequestRefresh);

        void OnPropertyChanged(object? s, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(_vm.CountPending) or nameof(_vm.CountToday)
                               or nameof(_vm.CountOverdue) or nameof(_vm.CountDone))
                Dispatcher.Invoke(RequestRefresh);
        }

        _vm.Items.CollectionChanged += OnCollectionChanged;
        _vm.PropertyChanged += OnPropertyChanged;

        this.Unloaded += (_, _) =>
        {
            _vm.Items.CollectionChanged -= OnCollectionChanged;
            _vm.PropertyChanged -= OnPropertyChanged;
            _notifTimer.Stop();
        };
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  ROOT LAYOUT
    // ══════════════════════════════════════════════════════════════════════════

    private UIElement BuildRoot()
    {
        // Topo: busca + ações; chips de aba, situação e período; corpo em cartões.
        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        top.Children.Add(BuildCommandBar());
        top.Children.Add(BuildChips());
        var root = new DockPanel { Margin = new Thickness(32, 12, 32, 24) };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(BuildContent());
        return root;
    }

    private UIElement BuildCommandBar()
    {
        var search = ModernUi.Borderless(null, "Buscar tarefa pelo título, chamado ou descrição", 16);
        search.TextChanged += (_, _) => { _vm.SearchText = search.Text; _page = 1; Refresh(); };

        var refresh = ModernUi.RoundButton("", "Atualizar", AppTheme.Surface3);
        refresh.Margin = new Thickness(0, 0, 8, 0);
        refresh.Click += (_, _) => { _vm.Load(); Refresh(); };
        var add = ModernUi.Primary("+  Nova tarefa");
        add.Click += (_, _) => { _vm.OpenNewCommand.Execute(null); ShowForm(null); };
        return ModernUi.CommandBar("", search, ModernUi.Row(0, refresh, add));
    }

    private UIElement BuildChips()
    {
        var row = new DockPanel { Margin = new Thickness(6, 12, 0, 0) };

        // Lista | Kanban
        _viewChips = ModernUi.ChipGroup(["Lista", "Kanban"], 0, i =>
        {
            var mode = i == 0 ? ViewMode.List : ViewMode.Kanban;
            if (mode != _viewMode) ToggleViewMode();
        });
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(right);

        var left = new WrapPanel();
        _tabChips = new WrapPanel { Margin = new Thickness(0, 0, 14, 0) };
        left.Children.Add(_tabChips);
        RefreshTabChips();

        string[] status = ["Todos", "Pendentes", "Atrasadas", "Hoje"];
        var statusChips = ModernUi.ChipGroup(["Todas", "Pendentes", "Atrasadas", "Vencem hoje"], 0, i =>
        {
            _statusFilter = status[i];
            _page = 1;
            Refresh();
        });
        statusChips.Margin = new Thickness(0, 0, 14, 0);
        left.Children.Add(statusChips);

        var period = Combo(["Todas as datas", "Hoje", "Esta semana", "Este mês"], 150);
        _getPeriod = () => period.SelectedIndex == 0 ? "Todas as tarefas" : period.SelectedItem as string;
        var sort = Combo(["Data de Vencimento", "Prioridade", "Título", "Criação"], 170);
        _getSort = () => sort.SelectedItem as string;
        right.Children.Add(period);
        right.Children.Add(sort);
        right.Children.Add(_viewChips);

        row.Children.Add(left);
        return row;
    }

    private ComboBox Combo(string[] items, double width)
    {
        var c = new ComboBox { ItemsSource = items, SelectedIndex = 0, Width = width, Margin = new Thickness(0, 0, 8, 6), FontSize = 12.5 };
        c.SelectionChanged += (_, _) => { _page = 1; RequestRefresh(); };
        return c;
    }

    /// <summary>Pendentes N / Concluídas N — as abas viram chips com a contagem.</summary>
    private void RefreshTabChips()
    {
        if (_tabChips == null) return;
        string[] tabs = [TabLabels.Mine, TabLabels.Done];
        ModernUi.ChipGroup([$"Pendentes  {_vm.CountPending}", $"Concluídas  {_vm.CountDone}"], Array.IndexOf(tabs, _activeTab),
            i => ActivateTab(tabs[i]), _tabChips);
    }

    private void ActivateTab(string label)
    {
        _activeTab = label;
        _page = 1;
        Refresh();
    }

    // ── View mode toggle ──────────────────────────────────────────────────────

    private void ToggleViewMode()
    {
        _viewMode = _viewMode == ViewMode.List ? ViewMode.Kanban : ViewMode.List;
        if (_viewMode == ViewMode.Kanban) ShowKanban();
        else ShowList();
    }

    private void ShowKanban()
    {
        if (_listRoot != null) _listRoot.Visibility = Visibility.Collapsed;

        if (_kanbanView == null)
        {
            _kanbanView = new TodoKanbanView(
                _vm,
                onCardClick: item =>
                {
                    if (_detailPanel == null || _detailContent == null) return;
                    _detailPanel.Visibility = Visibility.Visible;
                    _detailContent.Children.Clear();
                    _detailBuilder?.Populate(_detailContent, item);
                },
                onItemChanged: RequestRefresh);

            _kanbanRoot = _kanbanView.Build(GetFilteredItems());

            if (_contentGrid != null)
            {
                Grid.SetColumn(_kanbanRoot, 0);
                _contentGrid.Children.Insert(0, _kanbanRoot);
            }
        }
        else
        {
            _kanbanRoot!.Visibility = Visibility.Visible;
            _kanbanView.Populate(GetFilteredItems());
        }
    }

    private void ShowList()
    {
        if (_kanbanRoot != null) _kanbanRoot.Visibility = Visibility.Collapsed;
        if (_listRoot != null) _listRoot.Visibility = Visibility.Visible;
        RequestRefresh();
    }

    // ── Content ───────────────────────────────────────────────────────────────

    private UIElement BuildContent()
    {
        _contentGrid = new Grid();
        _contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tableArea = BuildTableArea();
        _listRoot = tableArea;
        Grid.SetColumn(tableArea, 0);
        _contentGrid.Children.Add(tableArea);

        _detailPanel = BuildDetailPanel();
        Grid.SetColumn(_detailPanel, 1);
        _contentGrid.Children.Add(_detailPanel);

        return _contentGrid;
    }

    private UIElement BuildTableArea()
    {
        var area = new DockPanel();
        var footer = BuildPaginationFooter();
        DockPanel.SetDock(footer, Dock.Bottom);
        area.Children.Add(footer);

        var sv = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        _tableBody = new StackPanel();
        sv.Content = _tableBody;
        area.Children.Add(sv);
        return area;
    }

    private WpfBorder BuildDetailPanel()
    {
        var panel = new Border
        {
            Width = 340,
            Background = AppTheme.Brush(AppTheme.Surface),
            BorderBrush = AppTheme.Brush(AppTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(4),
            Margin = new Thickness(14, 0, 0, 0),
            Visibility = Visibility.Collapsed,
        };

        _detailContent = new StackPanel();
        panel.Child = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _detailContent,
        };

        return panel;
    }

    private UIElement BuildPaginationFooter()
    {
        var bar = new DockPanel { Margin = new Thickness(2, 10, 0, 0) };
        _totalTb = ModernUi.Status();
        var pag = BuildPageButtons();
        DockPanel.SetDock(pag, Dock.Right);
        bar.Children.Add(pag);
        bar.Children.Add(_totalTb);
        return bar;
    }

    private UIElement BuildPageButtons()
    {
        Button PB(string glyph, string tip)
        {
            var b = ModernUi.RoundButton(glyph, tip, AppTheme.Surface3);
            b.Width = b.Height = 30;
            return b;
        }

        var btnPrev = PB("", "Página anterior"); btnPrev.Click += (_, _) => { if (_page > 1) { _page--; Refresh(); } };
        var btnNext = PB("", "Próxima página"); btnNext.Click += (_, _) => { _page++; Refresh(); };
        _pageTb = new TextBlock { FontSize = 12.5, Foreground = AppTheme.Brush(AppTheme.TextSub), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { btnPrev, _pageTb, btnNext } };
    }

    // ── Refresh guard ─────────────────────────────────────────────────────────
    private bool _refreshPending = false;

    private void RequestRefresh()
    {
        if (_refreshPending) return;
        _refreshPending = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, () =>
        {
            _refreshPending = false;
            Refresh();
        });
    }

    private void Refresh()
    {
        if (_tableBody == null) return;

        _tableBody.Children.Clear();
        _rowMap.Clear();

        RefreshTabChips();
        _vm.FilterGroup = _activeTab == TabLabels.Done ? "Concluídas" : "Todas";

        var items = GetFilteredItems();

        var total = items.Count;
        var pages = Math.Max(1, (int)Math.Ceiling(total / (double)12));
        _page = Math.Clamp(_page, 1, pages);
        var paged = items.Skip((_page - 1) * 12).Take(12).ToList();

        if (_totalTb != null) _totalTb.Text = $"Total: {total} tarefa{(total != 1 ? "s" : "")}";
        if (_pageTb != null) _pageTb.Text = $"{_page}";

        if (total == 0)
        {
            var empty = ModernUi.EmptyState("", _activeTab == TabLabels.Done ? "Nenhuma tarefa concluída por aqui." : "Nada pendente. Crie uma tarefa em + Nova tarefa.");
            empty.Margin = new Thickness(0, 80, 0, 0);
            _tableBody.Children.Add(empty);
            return;
        }

        var rowBuilder = new TodoRowBuilder(
            onToggle: item => { _vm.ToggleCommand.Execute(item); Refresh(); },
            onSelect: SelectRow);

        foreach (var item in paged)
        {
            var row = rowBuilder.Build(item);
            _rowMap[item.Id.ToString()] = row;
            _tableBody.Children.Add(row);
        }

        // Restore selection highlight
        if (_selected != null && _rowMap.TryGetValue(_selected.Id.ToString(), out var sel))
        {
            sel.Background = AppTheme.Brush(AppTheme.RowSelected);
            sel.Tag = "selected";
        }
    }

    private List<TodoItem> GetFilteredItems()
    {
        var items = _vm.Items.ToList();

        // Período
        var today = DateTime.Today;
        items = _getPeriod?.Invoke() switch
        {
            "Hoje" => items.Where(t => t.DueDate?.Date == today).ToList(),
            "Esta semana" => items.Where(t => t.DueDate?.Date >= today
                                            && t.DueDate?.Date <= today.AddDays(7)).ToList(),
            "Este mês" => items.Where(t => t.DueDate?.Date >= today
                                            && t.DueDate?.Date <= today.AddDays(30)).ToList(),
            _ => items, // "Todas as tarefas"
        };

        // Status
        items = _statusFilter switch
        {
            "Pendentes" => items.Where(t => !t.Done && !t.IsOverdue).ToList(),
            "Atrasadas" => items.Where(t => t.IsOverdue).ToList(),
            "Hoje" => items.Where(t => t.IsDueToday).ToList(),
            _ => items,
        };

        // Aba
        items = _activeTab switch
        {
            TabLabels.Mine => items.Where(t => !t.Done).ToList(),
            TabLabels.Done => items.Where(t => t.Done).ToList(),
            _ => items,
        };

        // Ordenação
        items = _getSort?.Invoke() switch
        {
            "Prioridade" => items.OrderBy(t => t.Priority).ToList(),
            "Título" => items.OrderBy(t => t.Title).ToList(),
            "Criação" => items.OrderByDescending(t => t.CreatedAt).ToList(),
            _ => items.OrderBy(t => t.DueDate ?? DateTime.MaxValue).ToList(), // Data de Vencimento
        };

        return items;
    }

    // ── Row selection ─────────────────────────────────────────────────────────

    private void SelectRow(TodoItem item, WpfBorder row)
    {
        foreach (var (_, r) in _rowMap)
        {
            r.Background = AppTheme.Brush(AppTheme.Surface);
            r.Tag = null;
        }

        _selected = item;
        row.Background = AppTheme.Brush(AppTheme.RowSelected);
        row.Tag = "selected";

        if (_detailPanel == null || _detailContent == null || _detailBuilder == null) return;

        _detailPanel.Visibility = Visibility.Visible;
        _detailContent.Children.Clear();
        _detailBuilder.Populate(_detailContent, item);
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

    // ── Form ──────────────────────────────────────────────────────────────────

    private void ShowForm(TodoItem? item)
    {
        if (_formOverlay == null || _formBuilder == null) return;
        _formOverlay.Visibility = Visibility.Visible;

        if (_formBuilder.TitleBox != null) _formBuilder.TitleBox.Text = _vm.FormTitle;
        if (_formBuilder.DescBox != null) _formBuilder.DescBox.Text = _vm.FormDescription;
        if (_formBuilder.TicketBox != null) _formBuilder.TicketBox.Text = _vm.FormTicketId ?? "";
        if (_formBuilder.DuePicker != null) _formBuilder.DuePicker.SelectedDate = _vm.FormDueDate;

        _formBuilder.SetCategory(_vm.FormCategory);
        _formBuilder.SetPriority(TodoDisplayMappers.PriorityLabel(_vm.FormPriority));

        if (_formBuilder.ErrorLabel != null)
        {
            _formBuilder.ErrorLabel.Text = "";
            _formBuilder.ErrorLabel.Visibility = Visibility.Collapsed;
        }

        _formBuilder.TitleBox?.Focus();
    }

    private void CloseForm()
    {
        if (_formOverlay != null) _formOverlay.Visibility = Visibility.Collapsed;
        _vm.CloseFormCommand.Execute(null);
        Refresh();
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  NOTIFICATIONS
    // ══════════════════════════════════════════════════════════════════════════

    private void CheckNotifications()
    {
        try
        {
            var overdues = _vm.Items.Where(t => t.IsOverdue).ToList();
            var dueTodays = _vm.Items.Where(t => t.IsDueToday && !t.IsOverdue).ToList();

            if (overdues.Any())
            {
                new ToastContentBuilder()
                    .AddText(overdues.Count == 1
                        ? $"⚠ Tarefa atrasada: {overdues[0].Title}"
                        : $"⚠ {overdues.Count} tarefas atrasadas")
                    .AddText(string.Join("\n", overdues.Take(3).Select(t => $"• {t.Title}")))
                    .Show();
            }
            else if (dueTodays.Any())
            {
                new ToastContentBuilder()
                    .AddText(dueTodays.Count == 1
                        ? $"📅 Vence hoje: {dueTodays[0].Title}"
                        : $"📅 {dueTodays.Count} tarefas vencem hoje")
                    .AddText(string.Join("\n", dueTodays.Take(3).Select(t => $"• {t.Title}")))
                    .Show();
            }
        }
        catch { }
    }
}

// ── Converter (mantido no mesmo arquivo por ser pequeno e sem dependências) ────

public class BoolToStringConverter : System.Windows.Data.IValueConverter
{
    private readonly string _true, _false;
    public BoolToStringConverter(string whenTrue, string whenFalse)
        => (_true, _false) = (whenTrue, whenFalse);
    public object Convert(object v, Type t, object p, System.Globalization.CultureInfo c)
        => v is true ? _true : _false;
    public object ConvertBack(object v, Type t, object p, System.Globalization.CultureInfo c)
        => throw new NotImplementedException();
}