// =============================================================================
//  DependencySearchPanelBuilder.cs — UI da aba "Busca de dependências"
// =============================================================================

using D365Assistant.Core.Services.Tools;
using D365Assistant.ViewModels;
using D365Assistant.Views.Tools.Components;
using D365Assistant.Views.Tools.Theme;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace D365Assistant.Views.Tools.Sections;

public sealed class DependencySearchPanelBuilder(DependencySearchViewModel vm)
{
    public UIElement Build()
    {
        var dock = new DockPanel { DataContext = vm };

        var config = ToolsUiFactory.Card(margin: new Thickness(0, 0, 0, 12));
        config.Child = BuildConfig();
        DockPanel.SetDock(config, Dock.Top);
        dock.Children.Add(config);

        var status = new TextBlock
        {
            FontSize = 12,
            Foreground = ToolsTheme.Brush(ToolsTheme.TextSub),
            Margin = new Thickness(2, 0, 0, 10),
            TextWrapping = TextWrapping.Wrap,
        };
        status.SetBinding(TextBlock.TextProperty, ToolsUiFactory.Bind(nameof(vm.StatusText)));
        DockPanel.SetDock(status, Dock.Top);
        dock.Children.Add(status);

        var snippetBox = new TextBox
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 90,
            Background = ToolsTheme.Brush(ToolsTheme.Bg),
            Foreground = ToolsTheme.Brush(ToolsTheme.Text),
            BorderBrush = ToolsTheme.Brush(ToolsTheme.Border),
            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            FontSize = 12,
            Padding = new Thickness(8),
            Margin = new Thickness(0, 10, 0, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            ToolTip = "Trecho completo da ocorrência selecionada",
        };
        DockPanel.SetDock(snippetBox, Dock.Bottom);
        dock.Children.Add(snippetBox);

        var list = BuildResultsList();
        list.SelectionChanged += (_, _) =>
            snippetBox.Text = list.SelectedItem is DependencyHit h ? $"{h.Kind} · {h.Name}\n{h.Snippet}" : "";
        dock.Children.Add(list);

        return dock;
    }

    private UIElement BuildConfig()
    {
        var panel = new StackPanel();

        panel.Children.Add(new TextBlock
        {
            Text = "Onde um campo, tabela ou texto é usado?",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = ToolsTheme.Brush(ToolsTheme.Text),
            Margin = new Thickness(0, 0, 0, 12),
        });

        panel.Children.Add(InputRow("URL do ambiente *", nameof(vm.EnvironmentUrl), "Ex: https://org.crm2.dynamics.com"));
        panel.Children.Add(InputRow("Termo *", nameof(vm.SearchTerm), "Ex: bzp_cnpj, cnpj, account"));

        var scopes = new WrapPanel { Margin = new Thickness(110, 2, 0, 10) };
        scopes.Children.Add(ScopeBox("Campos", nameof(vm.InFields)));
        scopes.Children.Add(ScopeBox("Web Resources", nameof(vm.InWebResources)));
        scopes.Children.Add(ScopeBox("Formulários", nameof(vm.InForms)));
        scopes.Children.Add(ScopeBox("Views", nameof(vm.InViews)));
        scopes.Children.Add(ScopeBox("Workflows/Fluxos", nameof(vm.InWorkflows)));
        scopes.Children.Add(ScopeBox("Plugin Steps", nameof(vm.InPluginSteps)));
        panel.Children.Add(scopes);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(110, 0, 0, 0) };

        var search = ToolsUiFactory.ActionButton("🔍  Buscar", ToolsTheme.Accent);
        search.MinWidth = 100;
        search.Command = vm.SearchCommand;
        search.SetBinding(UIElement.IsEnabledProperty, ToolsUiFactory.Bind(nameof(vm.IsBusy), converter: new InverseBoolConverter()));
        buttons.Children.Add(search);

        var cancel = ToolsUiFactory.ActionButton("■  Cancelar", ToolsTheme.Surface2);
        cancel.Margin = new Thickness(8, 0, 0, 0);
        cancel.Command = vm.CancelCommand;
        cancel.SetBinding(UIElement.IsEnabledProperty, ToolsUiFactory.Bind(nameof(vm.IsBusy)));
        buttons.Children.Add(cancel);

        var export = ToolsUiFactory.ActionButton("⬇  Exportar Excel", ToolsTheme.Surface2);
        export.Margin = new Thickness(8, 0, 0, 0);
        export.Click += (_, _) => Export();
        buttons.Children.Add(export);

        panel.Children.Add(buttons);
        panel.Children.Add(new TextBlock
        {
            Text = "ℹ  A busca lê os componentes do ambiente com o seu login (somente leitura). " +
                   "Em ambientes grandes, Campos e Web Resources podem levar alguns minutos.",
            FontSize = 10,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ToolsTheme.Brush(ToolsTheme.TextMuted),
            Margin = new Thickness(0, 10, 0, 0),
        });
        return panel;
    }

    private UIElement InputRow(string label, string binding, string tooltip)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(ToolsUiFactory.Label(label));
        var box = ToolsUiFactory.InputBox();
        box.ToolTip = tooltip;
        box.SetBinding(TextBox.TextProperty, ToolsUiFactory.Bind(binding, twoWay: true, trigger: UpdateSourceTrigger.PropertyChanged));
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter && vm.SearchCommand.CanExecute(null)) vm.SearchCommand.Execute(null); };
        Grid.SetColumn(box, 1);
        row.Children.Add(box);
        return row;
    }

    private static CheckBox ScopeBox(string text, string binding)
    {
        var cb = new CheckBox
        {
            Content = text,
            FontSize = 12,
            Foreground = ToolsTheme.Brush(ToolsTheme.Text),
            Margin = new Thickness(0, 0, 16, 6),
            Cursor = Cursors.Hand,
        };
        cb.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, ToolsUiFactory.Bind(binding, twoWay: true));
        return cb;
    }

    private ListView BuildResultsList()
    {
        var grid = new GridView { ColumnHeaderContainerStyle = ToolsUiFactory.DarkColumnHeader };
        grid.Columns.Add(ToolsUiFactory.GridCol("Tipo", nameof(DependencyHit.Kind), 130));
        grid.Columns.Add(ToolsUiFactory.GridCol("Nome", nameof(DependencyHit.Name), 280));
        grid.Columns.Add(ToolsUiFactory.GridCol("Tabela", nameof(DependencyHit.Entity), 150));
        grid.Columns.Add(ToolsUiFactory.GridCol("Trecho", nameof(DependencyHit.Snippet), 600));

        var list = new ListView
        {
            View = grid,
            Background = ToolsTheme.Brush(ToolsTheme.Surface),
            Foreground = ToolsTheme.Brush(ToolsTheme.Text),
            BorderBrush = ToolsTheme.Brush(ToolsTheme.Border),
            BorderThickness = new Thickness(1),
            FontSize = 12,
        };
        list.SetBinding(ItemsControl.ItemsSourceProperty, ToolsUiFactory.Bind(nameof(vm.Results)));
        return list;
    }

    private void Export()
    {
        if (vm.Results.Count == 0)
        {
            vm.StatusText = "Nada para exportar: faça uma busca primeiro.";
            return;
        }
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Excel (*.xlsx)|*.xlsx",
            FileName = $"dependencias_{SafeName(vm.SearchTerm)}_{DateTime.Now:yyyyMMdd_HHmm}.xlsx",
        };
        if (dlg.ShowDialog() != true) return;
        try { vm.ExportTo(dlg.FileName); }
        catch (Exception ex) { vm.StatusText = $"✗ Erro ao exportar: {ex.Message}"; }
    }

    private static string SafeName(string s)
    {
        var name = string.Concat(s.Trim().Where(c => !System.IO.Path.GetInvalidFileNameChars().Contains(c)));
        return string.IsNullOrEmpty(name) ? "busca" : name;
    }
}
