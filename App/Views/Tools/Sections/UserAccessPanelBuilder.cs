// =============================================================================
//  UserAccessPanelBuilder.cs — UI da ferramenta "Comparar roles e teams"
// =============================================================================

using D365Assistant.Core.Services.Tools;
using D365Assistant.ViewModels;
using D365Assistant.Views.Tools.Components;
using D365Assistant.Views.Tools.Theme;
using System.Windows;
using System.Windows.Controls;

namespace D365Assistant.Views.Tools.Sections;

public sealed class UserAccessPanelBuilder(UserAccessViewModel vm)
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

        var colA = ToolsUiFactory.GridCol("A", nameof(AccessRow.A), 170);
        var colB = ToolsUiFactory.GridCol("B", nameof(AccessRow.B), 170);
        // Cabeçalhos das colunas A/B mostram o nome de cada usuário.
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.HeaderA)) colA.Header = vm.HeaderA;
            if (e.PropertyName == nameof(vm.HeaderB)) colB.Header = vm.HeaderB;
        };

        dock.Children.Add(ToolsUiFactory.DarkList(nameof(vm.Rows),
            ToolsUiFactory.GridCol("Tipo", nameof(AccessRow.Kind), 80),
            ToolsUiFactory.GridCol("Nome", nameof(AccessRow.Name), 340),
            colA,
            colB,
            ToolsUiFactory.GridCol("Situação", nameof(AccessRow.Status), 90)));
        return dock;
    }

    private UIElement BuildConfig()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = "Roles e equipes de um usuário, ou a diferença entre dois",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = ToolsTheme.Brush(ToolsTheme.Text),
            Margin = new Thickness(0, 0, 0, 12),
        });

        void Run() { if (vm.CompareCommand.CanExecute(null)) vm.CompareCommand.Execute(null); }
        panel.Children.Add(ToolsUiFactory.LabeledInput("URL do ambiente *", nameof(vm.EnvironmentUrl), "Ex: https://org.crm2.dynamics.com", Run));
        panel.Children.Add(ToolsUiFactory.LabeledInput("Usuário A *", nameof(vm.UserA), "GUID do systemuser ou e-mail (UPN)", Run));
        panel.Children.Add(ToolsUiFactory.LabeledInput("Usuário B", nameof(vm.UserB), "Opcional: preencha para comparar", Run));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(110, 0, 0, 0) };
        var compare = ToolsUiFactory.ActionButton("Buscar / comparar", ToolsTheme.Accent);
        compare.Command = vm.CompareCommand;
        compare.SetBinding(UIElement.IsEnabledProperty, ToolsUiFactory.Bind(nameof(vm.IsBusy), converter: new InverseBoolConverter()));
        buttons.Children.Add(compare);

        var export = ToolsUiFactory.ActionButton("⬇  Exportar Excel", ToolsTheme.Surface2);
        export.Margin = new Thickness(8, 0, 0, 0);
        export.Click += (_, _) =>
        {
            if (vm.Rows.Count == 0) { vm.StatusText = "Nada para exportar: faça uma busca primeiro."; return; }
            var err = ToolsUiFactory.SaveExcel($"acessos_{DateTime.Now:yyyyMMdd_HHmm}.xlsx", vm.ExportTo);
            if (err is not null) vm.StatusText = err;
        };
        buttons.Children.Add(export);
        panel.Children.Add(buttons);
        panel.Children.Add(new TextBlock
        {
            Text = "ℹ  Roles atribuídas diretamente ao usuário; as herdadas pelas equipes não entram. Veja as equipes na lista.",
            FontSize = 10,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ToolsTheme.Brush(ToolsTheme.TextMuted),
            Margin = new Thickness(0, 10, 0, 0),
        });
        return panel;
    }
}
