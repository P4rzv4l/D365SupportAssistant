// =============================================================================
//  UserAccessPanelBuilder.cs — Tela "Comparar permissões".
//  Usuários na barra de comando, BU, roles e equipes em cartões, filtro por
//  situação (quem tem o quê) quando há dois usuários.
// =============================================================================

using D365Assistant.Core.Services.Tools;
using D365Assistant.ViewModels;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections;

public sealed class UserAccessPanelBuilder(UserAccessViewModel vm)
{
    private static readonly (string, System.Windows.Media.Color)[] KindColors = [("Role", AppTheme.Blue), ("Role via equipe", AppTheme.Orange), ("Equipe", AppTheme.Purple), ("BU", AppTheme.Green)];
    private Func<AccessRow, bool> _filter = _ => true;

    public UIElement Build()
    {
        void Run() { if (vm.CompareCommand.CanExecute(null)) vm.CompareCommand.Execute(null); }
        var fields = new StackPanel
        {
            Children =
            {
                Borderless(nameof(vm.UserA), "Usuário: GUID do systemuser ou e-mail", 16, Run),
                SubField("", Borderless(nameof(vm.UserB), "Outro usuário para comparar (opcional)", onEnter: Run)),
                SubField("", Borderless(nameof(vm.EnvironmentUrl), "URL do ambiente, ex.: https://org.crm2.dynamics.com", onEnter: Run)),
            },
        };
        var go = RoundButton("", "Buscar / comparar (Enter)");
        go.Command = vm.CompareCommand;
        go.SetBinding(UIElement.IsEnabledProperty, ToolsUiFactory.Bind(nameof(vm.IsBusy), converter: new InverseBoolConverter()));

        var note = Hint("\"Role\" é atribuída direto ao usuário; \"Role via equipe\" vem das equipes de que ele é membro. BU é a unidade de negócio.", 11);
        note.Margin = new Thickness(8, 12, 0, 0);
        return Page(vm, Results(), CommandBar("", fields, go), note);
    }

    private UIElement Results()
    {
        var view = CollectionViewSource.GetDefaultView(vm.Rows);
        view.Filter = o => _filter((AccessRow)o);

        var export = Secondary("Exportar Excel", "");
        export.Click += (_, _) =>
        {
            if (vm.Rows.Count == 0) { vm.StatusText = "Nada para exportar: faça uma busca primeiro."; return; }
            var err = ToolsUiFactory.SaveExcel($"acessos_{DateTime.Now:yyyyMMdd_HHmm}.xlsx", vm.ExportTo);
            if (err is not null) vm.StatusText = err;
        };

        var dock = new DockPanel();
        var header = Header(Status(nameof(vm.StatusText)), export);
        DockPanel.SetDock(header, Dock.Top); dock.Children.Add(header);
        var busy = BusyBar(nameof(vm.IsBusy));
        DockPanel.SetDock(busy, Dock.Top); dock.Children.Add(busy);
        var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(filters, Dock.Top); dock.Children.Add(filters);

        var single = CardTemplate(nameof(AccessRow.Name), nameof(AccessRow.Kind), badgeColors: KindColors, badgeWidth: 64);
        var compare = CardTemplate(nameof(AccessRow.Name), nameof(AccessRow.Kind), nameof(AccessRow.Status), badgeColors: KindColors, badgeWidth: 64);
        var list = CardList(single, view);
        dock.Children.Add(WithEmpty(list, EmptyState("", "As roles e equipes do usuário aparecem aqui."), () => vm.Rows.Count == 0, vm.Rows));

        vm.Rows.CollectionChanged += (_, _) =>
        {
            var two = vm.HeaderB != "—" && vm.HeaderB != "B";
            list.ItemTemplate = two ? compare : single;
            Filters(filters, view, two);
        };
        return dock;
    }

    /// <summary>Com dois usuários: Todos / Só em A / Só em B / Em ambos. Com um: Todos / Roles / Equipes.</summary>
    private void Filters(WrapPanel panel, ICollectionView view, bool two)
    {
        if (vm.Rows.Count == 0) { panel.Children.Clear(); _filter = _ => true; return; }
        int N(Func<AccessRow, bool> f) => vm.Rows.Count(f);
        (string Label, Func<AccessRow, bool> F)[] opts = two
            ?
            [
                ($"Todos  {vm.Rows.Count}", _ => true),
                ($"Só {vm.HeaderA}  {N(r => r.InA && !r.InB)}", r => r.InA && !r.InB),
                ($"Só {vm.HeaderB}  {N(r => !r.InA && r.InB)}", r => !r.InA && r.InB),
                ($"Em ambos  {N(r => r.InA && r.InB)}", r => r.InA && r.InB),
            ]
            :
            [
                ($"Todos  {vm.Rows.Count}", _ => true),
                ($"Roles  {N(r => r.Kind.StartsWith("Role"))}", r => r.Kind.StartsWith("Role")),
                ($"Equipes  {N(r => r.Kind == "Equipe")}", r => r.Kind == "Equipe"),
            ];
        _filter = _ => true;
        view.Refresh();
        ChipGroup(opts.Select(o => o.Label).ToList(), 0, i => { _filter = opts[i].F; view.Refresh(); }, panel);
    }
}
