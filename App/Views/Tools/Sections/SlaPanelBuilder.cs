// =============================================================================
//  SlaPanelBuilder.cs — UI da ferramenta "SLA"
// =============================================================================

using D365Assistant.Core.Services.Tools;
using D365Assistant.ViewModels;
using D365Assistant.Views.Tools.Components;
using D365Assistant.Views.Tools.Theme;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace D365Assistant.Views.Tools.Sections;

public sealed class SlaPanelBuilder(SlaViewModel vm)
{
    public UIElement Build()
    {
        var dock = new DockPanel { DataContext = vm };

        var config = ToolsUiFactory.Card(margin: new Thickness(0, 0, 0, 12));
        config.Child = BuildConfig();
        DockPanel.SetDock(config, Dock.Top);
        dock.Children.Add(config);

        var status = ToolsUiFactory.StatusLine(nameof(vm.StatusText));
        DockPanel.SetDock(status, Dock.Top);
        dock.Children.Add(status);

        var details = DetailsBox();
        DockPanel.SetDock(details, Dock.Bottom);
        dock.Children.Add(details);

        var list = ToolsUiFactory.DarkList(nameof(vm.Items),
            ToolsUiFactory.GridCol("Seq", nameof(SlaItemInfo.Sequence), 45),
            ToolsUiFactory.GridCol("Item", nameof(SlaItemInfo.Name), 220),
            ToolsUiFactory.GridCol("Aviso", nameof(SlaItemInfo.Warn), 75),
            ToolsUiFactory.GridCol("Falha", nameof(SlaItemInfo.Failure), 75),
            ToolsUiFactory.GridCol("Aplicável quando", nameof(SlaItemInfo.ApplicableWhen), 260),
            ToolsUiFactory.GridCol("Sucesso quando", nameof(SlaItemInfo.SuccessWhen), 220),
            ToolsUiFactory.GridCol("KPI", nameof(SlaItemInfo.Kpi), 140),
            ToolsUiFactory.GridCol("Pausa", nameof(SlaItemInfo.Pause), 90),
            ToolsUiFactory.GridCol("Ação", nameof(SlaItemInfo.Action), 160));
        list.SelectionChanged += (_, _) => details.Text = list.SelectedItem is SlaItemInfo i
            ? $"{i.Name}  ·  aviso {i.Warn}  ·  falha {i.Failure}  ·  horário comercial: {Or(i.BusinessHours)}\n\n" +
              $"APLICÁVEL QUANDO\n{Or(i.ApplicableWhenXml)}\n\nSUCESSO QUANDO\n{Or(i.SuccessXml)}"
            : "";
        dock.Children.Add(list);
        return dock;
    }

    private static string Or(string s) => string.IsNullOrWhiteSpace(s) ? "(não configurado)" : s;

    private UIElement BuildConfig()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = "Itens de um SLA: prazos, condições, KPI, pausa e ação",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = ToolsTheme.Brush(ToolsTheme.Text),
            Margin = new Thickness(0, 0, 0, 12),
        });
        panel.Children.Add(ToolsUiFactory.LabeledInput("URL do ambiente *", nameof(vm.EnvironmentUrl),
            "Ex: https://org.crm2.dynamics.com", () => vm.LoadSlasCommand.Execute(null)));

        var row = new Grid { Margin = new Thickness(0, 0, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(ToolsUiFactory.Label("SLA"));

        var combo = new ComboBox
        {
            DisplayMemberPath = nameof(SlaSummary.Display),
            FontSize = 13,
            Padding = new Thickness(8, 6, 8, 6),
            ToolTip = "Ao escolher um SLA, os itens são carregados.",
        };
        combo.SetBinding(ItemsControl.ItemsSourceProperty, ToolsUiFactory.Bind(nameof(vm.Slas)));
        combo.SetBinding(Selector.SelectedItemProperty, ToolsUiFactory.Bind(nameof(vm.SelectedSla), twoWay: true));
        Grid.SetColumn(combo, 1);
        row.Children.Add(combo);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0) };
        var load = ToolsUiFactory.ActionButton("Carregar SLAs", ToolsTheme.Accent);
        load.Command = vm.LoadSlasCommand;
        load.SetBinding(UIElement.IsEnabledProperty, ToolsUiFactory.Bind(nameof(vm.IsBusy), converter: new InverseBoolConverter()));
        buttons.Children.Add(load);

        var export = ToolsUiFactory.ActionButton("⬇  Exportar Excel", ToolsTheme.Surface2);
        export.Margin = new Thickness(8, 0, 0, 0);
        export.Click += (_, _) =>
        {
            if (vm.Items.Count == 0) { vm.StatusText = "Nada para exportar: escolha um SLA primeiro."; return; }
            var err = ToolsUiFactory.SaveExcel($"sla_{DateTime.Now:yyyyMMdd_HHmm}.xlsx", vm.ExportTo);
            if (err is not null) vm.StatusText = err;
        };
        buttons.Children.Add(export);
        Grid.SetColumn(buttons, 2);
        row.Children.Add(buttons);

        panel.Children.Add(row);
        return panel;
    }

    private static TextBox DetailsBox() => new()
    {
        IsReadOnly = true,
        TextWrapping = TextWrapping.Wrap,
        Height = 140,
        Background = ToolsTheme.Brush(ToolsTheme.Bg),
        Foreground = ToolsTheme.Brush(ToolsTheme.Text),
        BorderBrush = ToolsTheme.Brush(ToolsTheme.Border),
        FontFamily = new System.Windows.Media.FontFamily("Consolas"),
        FontSize = 12,
        Padding = new Thickness(8),
        Margin = new Thickness(0, 10, 0, 0),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        ToolTip = "Condições completas (FetchXML) do item selecionado",
    };
}
