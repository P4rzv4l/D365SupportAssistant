// =============================================================================
//  SlaPanelBuilder.cs — Tela "SLA".
//  Ambiente na barra de comando, SLA escolhido numa lista, itens em cartões e
//  as condições completas (FetchXML) no painel ao lado.
// =============================================================================

using D365Assistant.Core.Services.Tools;
using D365Assistant.ViewModels;
using D365Assistant.Views.Tools.Components;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections;

public sealed class SlaPanelBuilder(SlaViewModel vm)
{
    public UIElement Build()
    {
        void Load() { if (vm.LoadSlasCommand.CanExecute(null)) vm.LoadSlasCommand.Execute(null); }

        var combo = new ComboBox { DisplayMemberPath = nameof(SlaSummary.Display), FontSize = 14, ToolTip = "Ao escolher um SLA, os itens são carregados." };
        combo.SetBinding(ItemsControl.ItemsSourceProperty, ToolsUiFactory.Bind(nameof(vm.Slas)));
        combo.SetBinding(Selector.SelectedItemProperty, ToolsUiFactory.Bind(nameof(vm.SelectedSla), twoWay: true));

        var fields = new StackPanel
        {
            Children =
            {
                Borderless(nameof(vm.EnvironmentUrl), "URL do ambiente, ex.: https://org.crm2.dynamics.com", 16, Load),
                combo,
            },
        };
        combo.Margin = new Thickness(0, 10, 0, 0);

        var go = RoundButton("", "Carregar SLAs (Enter)");
        go.Command = vm.LoadSlasCommand;
        go.SetBinding(UIElement.IsEnabledProperty, ToolsUiFactory.Bind(nameof(vm.IsBusy), converter: new InverseBoolConverter()));

        return Page(vm, Results(), CommandBar("", fields, go));
    }

    private UIElement Results()
    {
        var export = Secondary("Exportar Excel", "");
        export.Click += (_, _) =>
        {
            if (vm.Items.Count == 0) { vm.StatusText = "Nada para exportar: escolha um SLA primeiro."; return; }
            var err = ToolsUiFactory.SaveExcel($"sla_{DateTime.Now:yyyyMMdd_HHmm}.xlsx", vm.ExportTo);
            if (err is not null) vm.StatusText = err;
        };

        var dock = new DockPanel();
        var header = Header(Status(nameof(vm.StatusText)), export);
        DockPanel.SetDock(header, Dock.Top); dock.Children.Add(header);
        var busy = BusyBar(nameof(vm.IsBusy));
        DockPanel.SetDock(busy, Dock.Top); dock.Children.Add(busy);

        var list = CardList(CardTemplate(nameof(SlaItemInfo.Name), nameof(SlaItemInfo.Sequence), nameof(SlaItemInfo.Deadlines),
            nameof(SlaItemInfo.ApplicableWhen), badgeWidth: 32), vm.Items);
        var detail = new DetailPane("Selecione um item para ver as condições completas.");
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is SlaItemInfo i)
                detail.Show(i.Name,
                    $"{i.Deadlines} · horário comercial: {Or(i.BusinessHours)}\nKPI: {Or(i.Kpi)} · pausa: {Or(i.Pause)} · ação: {Or(i.Action)}",
                    $"APLICÁVEL QUANDO\n{Or(i.ApplicableWhen)}\n{Or(i.ApplicableWhenXml)}\n\nSUCESSO QUANDO\n{Or(i.SuccessWhen)}\n{Or(i.SuccessXml)}");
            else detail.Clear();
        };

        var body = WithEmpty(list, EmptyState("", "Carregue os SLAs do ambiente e escolha um para ver os itens."), () => vm.Items.Count == 0, vm.Items);
        dock.Children.Add(Split(body, detail.Root, ratio: 0.6));
        return dock;
    }

    private static string Or(string s) => string.IsNullOrWhiteSpace(s) ? "(não configurado)" : s;
}
