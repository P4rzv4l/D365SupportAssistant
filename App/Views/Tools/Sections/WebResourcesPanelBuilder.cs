// =============================================================================
//  WebResourcesPanelBuilder.cs — Tela "Web resources".
//  Nome e ambiente na barra de comando, tipo como chips, resultados em cartões
//  com filtros locais (tipo com contagem, solução, texto) e detalhe ao lado.
// =============================================================================

using D365Assistant.Core.Models.WebResource;
using D365Assistant.Core.Services;
using D365Assistant.ViewModels;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using D365Assistant.Views.Tools.Sections.Comparator;
using D365Assistant.Views.Tools.Sections.Viewer;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections;

public sealed class WebResourcesPanelBuilder
{
    private readonly WebResourcesViewModel _vm;
    private readonly HttpClient _http;
    private readonly IExternalAuthService _auth;
    private readonly VaultViewModel _vault;
    private readonly VaultService _vaultService;
    private WebResourceTableBuilder? _table;
    private WebResourceDetailPanel? _detail;
    private WebResourceViewerOverlay? _viewer;
    private WebResourceComparatorOverlay? _comparator;

    private string _localSearch = "";
    private int? _typeFilter;     // -999 = "outros"
    private bool? _managedFilter;
    private readonly WrapPanel _typeChips = new() { VerticalAlignment = VerticalAlignment.Center };
    private Grid? _listHost;

    public WebResourcesPanelBuilder(WebResourcesViewModel vm, HttpClient http, IExternalAuthService auth, VaultViewModel vault, VaultService vaultService)
    {
        _vm = vm;
        _http = http;
        _auth = auth;
        _vault = vault;
        _vaultService = vaultService;
        _vm.Items.CollectionChanged += (_, _) => { _typeFilter = null; RefreshTypeChips(); ApplyLocalFilters(); };
    }

    public UIElement Build()
    {
        _viewer = new WebResourceViewerOverlay(_http, _auth);
        _comparator = new WebResourceComparatorOverlay(_http, _auth, _vault, _vaultService);
        _detail = new WebResourceDetailPanel(_vm,
            onViewContent: async r => await _viewer.ShowAsync(r, _vm.EnvironmentUrl),
            onCompare: r => _comparator.Show(r));
        _table = new WebResourceTableBuilder(item => _detail.Show(item));

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.Children.Add(Page(_vm, Results(), SearchBar(), TypeRow()));
        _detail.Root.Margin = new Thickness(14, 0, 0, 0);
        Grid.SetColumn(_detail.Root, 1);
        root.Children.Add(_detail.Root);

        Grid.SetColumnSpan(_viewer.Root, 2);
        root.Children.Add(_viewer.Root);
        Grid.SetColumnSpan(_comparator.Root, 2);
        root.Children.Add(_comparator.Root);
        return root;
    }

    private UIElement SearchBar()
    {
        void Run() { if (_vm.SearchCommand.CanExecute(null)) _vm.SearchCommand.Execute(null); }
        var fields = new StackPanel
        {
            Children =
            {
                Borderless(nameof(_vm.FilterText), "Parte do nome lógico, ex.: new_/scripts ou account", 16, Run),
                SubField("", Borderless(nameof(_vm.EnvironmentUrl), "URL do ambiente; o login é pedido na primeira busca", onEnter: Run)),
            },
        };
        var go = RoundButton("", "Buscar (Enter)");
        go.Command = _vm.SearchCommand;
        go.SetBinding(UIElement.IsEnabledProperty, ToolsUiFactory.Bind(nameof(_vm.IsBusy), converter: new InverseBoolConverter()));
        var clear = RoundButton("", "Limpar resultados", AppTheme.Surface3);
        clear.Command = _vm.ClearResultsCommand;
        clear.Margin = new Thickness(0, 0, 8, 0);
        return CommandBar("", fields, Row(0, clear, go));
    }

    /// <summary>Tipo que a busca traz (no servidor), como chips de escolha única.</summary>
    private UIElement TypeRow()
    {
        var options = WebResourcesViewModel.TypeOptions;
        var current = _vm.SelectedType is { } s ? options.ToList().IndexOf(s) : 0;
        var chips = ChipGroup(options.Select(o => o.Label).ToList(), Math.Max(0, current), i => _vm.SelectedType = options[i]);
        var label = Hint("Tipo", 12);
        label.Margin = new Thickness(0, 0, 10, 6);
        DockPanel.SetDock(label, Dock.Left);
        return new DockPanel { Margin = new Thickness(6, 12, 0, 0), Children = { label, chips } };
    }

    private UIElement Results()
    {
        var dock = new DockPanel();

        var status = Status();
        status.SetBinding(TextBlock.TextProperty, ToolsUiFactory.Bind(nameof(_vm.StatusText)));
        status.SetBinding(TextBlock.ForegroundProperty, ToolsUiFactory.Bind(nameof(_vm.StatusColor), converter: new ColorStringToBrushConverter()));
        var header = Header(status);
        DockPanel.SetDock(header, Dock.Top); dock.Children.Add(header);
        var busy = BusyBar(nameof(_vm.IsBusy));
        DockPanel.SetDock(busy, Dock.Top); dock.Children.Add(busy);

        // Filtros locais: tipo (com contagem), solução e texto
        var local = Borderless(null, "Filtrar resultados...", 12.5);
        local.Width = 200;
        local.TextChanged += (_, _) => { _localSearch = local.Text; ApplyLocalFilters(); };
        var search = new Border
        {
            Background = AppTheme.Brush(AppTheme.Surface),
            BorderBrush = AppTheme.Brush(AppTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 4, 12, 4),
            Margin = new Thickness(0, 0, 12, 6),
            Child = Row(8, Icon("", 11, AppTheme.TextMuted), local),
        };
        bool?[] managed = [null, true, false];
        var managedChips = ChipGroup(["Todas as soluções", "Gerenciado", "Não gerenciado"], 0, i => { _managedFilter = managed[i]; ApplyLocalFilters(); });
        managedChips.Margin = new Thickness(12, 0, 0, 0);

        var filters = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        filters.SetBinding(UIElement.VisibilityProperty, ToolsUiFactory.Bind(nameof(_vm.HasResults), converter: new BoolToVisibilityConverter()));
        DockPanel.SetDock(search, Dock.Left); filters.Children.Add(search);
        DockPanel.SetDock(managedChips, Dock.Right); filters.Children.Add(managedChips);
        filters.Children.Add(_typeChips);
        DockPanel.SetDock(filters, Dock.Top); dock.Children.Add(filters);

        _listHost = WithEmpty(_table!.Build(), EmptyState("", "Os web resources encontrados aparecem aqui. Clique em um para ver detalhes, abrir o conteúdo ou comparar com outro ambiente."),
            () => !_vm.HasResults);
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(_vm.HasResults)) Refresh(_listHost); };
        dock.Children.Add(_listHost);
        return dock;
    }

    /// <summary>Chips de tipo com a contagem que veio da busca; clicar filtra a lista.</summary>
    private void RefreshTypeChips()
    {
        // Conta direto da lista: os totais da VM só são gravados depois que todos os itens entram.
        var items = _vm.Items;
        int?[] codes = [null, 3, 1, 2, -999];
        string[] labels =
        [
            $"Todos  {items.Count}", $"JavaScript  {items.Count(w => w.TypeCode == 3)}", $"HTML  {items.Count(w => w.TypeCode == 1)}",
            $"CSS  {items.Count(w => w.TypeCode == 2)}", $"Outros  {items.Count(w => w.TypeCode is not (1 or 2 or 3))}",
        ];
        ChipGroup(labels, Math.Max(0, Array.IndexOf(codes, _typeFilter)), i => { _typeFilter = codes[i]; ApplyLocalFilters(); }, _typeChips);
    }

    private void ApplyLocalFilters()
    {
        if (_table == null) return;
        var filtered = _vm.Items.AsEnumerable();

        if (!string.IsNullOrWhiteSpace(_localSearch))
        {
            var q = _localSearch.Trim();
            filtered = filtered.Where(r => r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                           r.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase));
        }
        if (_typeFilter != null)
            filtered = _typeFilter == -999
                ? filtered.Where(r => r.TypeCode is not (1 or 2 or 3))
                : filtered.Where(r => r.TypeCode == _typeFilter);
        if (_managedFilter != null)
            filtered = filtered.Where(r => r.IsManaged == _managedFilter);

        _table.Populate(filtered);
    }
}
