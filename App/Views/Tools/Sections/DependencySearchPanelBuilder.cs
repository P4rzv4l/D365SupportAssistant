// =============================================================================
//  DependencySearchPanelBuilder.cs — Tela "Busca de dependências".
//  Barra de busca em destaque, lugares como chips, resultados em lista de
//  cartões filtrável por tipo e o trecho completo no painel ao lado.
// =============================================================================

using D365Assistant.Core.Services.Tools;
using D365Assistant.ViewModels;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections;

public sealed class DependencySearchPanelBuilder(DependencySearchViewModel vm)
{
    /// <summary>Tipo → cor do selo; mesma ordem dos chips de filtro.</summary>
    private static readonly (string Kind, Color Color)[] Kinds =
    [
        ("Campo", AppTheme.Blue), ("Formulário", AppTheme.Purple), ("View", AppTheme.Green),
        ("Web Resource", AppTheme.Yellow), ("Workflow/Fluxo", AppTheme.Orange), ("Plugin Step", AppTheme.Red),
    ];

    private string? _kindFilter;
    private ICollectionView _view = null!;

    public UIElement Build()
    {
        _view = CollectionViewSource.GetDefaultView(vm.Results);
        _view.Filter = o => _kindFilter is null || ((DependencyHit)o).Kind == _kindFilter;
        return Page(vm, Results(), SearchBar(), ScopeRow());
    }

    private UIElement SearchBar()
    {
        void Run() { if (vm.SearchCommand.CanExecute(null)) vm.SearchCommand.Execute(null); }
        var fields = new StackPanel
        {
            Children =
            {
                Borderless(nameof(vm.SearchTerm), "Nome de campo, tabela ou qualquer texto (ex.: cnpj, account)", 16, Run),
                SubField("", Borderless(nameof(vm.EnvironmentUrl), "URL do ambiente, ex.: https://org.crm2.dynamics.com", onEnter: Run)),
            },
        };
        return CommandBar("", fields, GoStop("", "Buscar (Enter)", vm.SearchCommand, vm.CancelCommand, nameof(vm.IsBusy)));
    }

    private UIElement ScopeRow()
    {
        var label = Hint("Procurar em", 12);
        label.Margin = new Thickness(0, 0, 10, 6);
        var note = Hint("Somente leitura, com o seu login. Campos e Web Resources podem levar alguns minutos em ambientes grandes.", 11);
        note.Margin = new Thickness(6, 0, 0, 6);
        return new WrapPanel
        {
            Margin = new Thickness(6, 12, 0, 0),
            Children =
            {
                label,
                Chip("Campos", nameof(vm.InFields)), Chip("Formulários", nameof(vm.InForms)), Chip("Views", nameof(vm.InViews)),
                Chip("Web Resources", nameof(vm.InWebResources)), Chip("Workflows e fluxos", nameof(vm.InWorkflows)),
                Chip("Plugin steps", nameof(vm.InPluginSteps)),
                note,
            },
        };
    }

    private UIElement Results()
    {
        var dock = new DockPanel();
        var export = Secondary("Exportar Excel", "");
        export.Click += (_, _) => Export();
        var header = Header(Status(nameof(vm.StatusText)), export);
        DockPanel.SetDock(header, Dock.Top); dock.Children.Add(header);
        var busy = BusyBar(nameof(vm.IsBusy));
        DockPanel.SetDock(busy, Dock.Top); dock.Children.Add(busy);

        var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(filters, Dock.Top); dock.Children.Add(filters);
        vm.Results.CollectionChanged += (_, _) => RefreshFilters(filters);
        RefreshFilters(filters); // o VM é único: pode já ter resultados de antes

        var list = CardList(CardTemplate(nameof(DependencyHit.Name), nameof(DependencyHit.Kind), nameof(DependencyHit.Entity),
            nameof(DependencyHit.Snippet), Kinds.Select(k => (k.Kind, k.Color)), monoSub: true, badgeWidth: 108), _view);
        var detail = new DetailPane("Selecione um resultado para ver o trecho completo.");
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is DependencyHit h)
                detail.Show(h.Name, string.IsNullOrEmpty(h.Entity) ? h.Kind : $"{h.Kind} · tabela {h.Entity}", h.Snippet);
            else detail.Clear();
        };

        var body = WithEmpty(list, EmptyState("", "Os lugares onde o termo aparece vão surgir aqui."), () => vm.Results.Count == 0, vm.Results);
        dock.Children.Add(Split(body, detail.Root, ratio: 0.6));
        return dock;
    }

    /// <summary>Um chip por tipo encontrado, com a contagem; clicar filtra a lista.</summary>
    private void RefreshFilters(WrapPanel panel)
    {
        if (vm.Results.Count == 0) { _kindFilter = null; panel.Children.Clear(); return; }
        var counts = vm.Results.GroupBy(h => h.Kind).ToDictionary(g => g.Key, g => g.Count());
        var kinds = new List<string?> { null };
        kinds.AddRange(Kinds.Select(k => k.Kind).Where(counts.ContainsKey));
        var labels = kinds.Select(k => k is null ? $"Todos  {vm.Results.Count}" : $"{k}  {counts[k]}").ToList();
        ChipGroup(labels, Math.Max(0, kinds.IndexOf(_kindFilter)), i => { _kindFilter = kinds[i]; _view.Refresh(); }, panel);
    }

    private void Export()
    {
        if (vm.Results.Count == 0)
        {
            vm.StatusText = "Nada para exportar: faça uma busca primeiro.";
            return;
        }
        if (ToolsUiFactory.PickSaveFile($"dependencias_{SafeName(vm.SearchTerm)}_{DateTime.Now:yyyyMMdd_HHmm}.xlsx", "Excel (*.xlsx)|*.xlsx") is not { } path) return;
        try { vm.ExportTo(path); }
        catch (Exception ex) { vm.StatusText = $"✗ Erro ao exportar: {ex.Message}"; }
    }

    private static string SafeName(string s)
    {
        var name = string.Concat(s.Trim().Where(c => !System.IO.Path.GetInvalidFileNameChars().Contains(c)));
        return string.IsNullOrEmpty(name) ? "busca" : name;
    }
}
