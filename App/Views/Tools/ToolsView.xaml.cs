// =============================================================================
//  ToolsView.xaml.cs — Orquestrador do ToolsView (refatorado)
// =============================================================================

using D365Assistant.ViewModels;
using D365Assistant.Views.Tools.Components;
using D365Assistant.Views.Tools.Sections;
using D365Assistant.Views.Tools.Theme;
using D365Assistant.Views.Flows.Sections;
using D365Assistant.Core.Services;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;

namespace D365Assistant.Views;

public partial class ToolsView : Page
{
    private readonly WebResourcesViewModel _vm;

    // Abas em ordem de exibição: botão + painel. Nova ferramenta = nova entrada aqui.
    private readonly List<(Button Tab, Border Panel)> _tabs = [];

    public ToolsView(
        WebResourcesViewModel vm,
        HttpClient http,
        IExternalAuthService auth,
        VaultViewModel vault,
        VaultService vaultService,
        FlowsViewModel flowsVm,
        DependencySearchViewModel dependencyVm)
    {
        _vm = vm;
        DataContext = vm;
        Title = "Ferramentas";
        Background = ToolsTheme.Brush(ToolsTheme.Bg);

        var root = new DockPanel { Margin = new Thickness(24, 20, 24, 20) };

        var header = BuildHeader();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var tabBar = new StackPanel { Orientation = Orientation.Horizontal };
        var tabBarBorder = new Border
        {
            BorderBrush = ToolsTheme.Brush(ToolsTheme.Surface2),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Margin = new Thickness(0, 0, 0, 20),
            Child = tabBar,
        };
        DockPanel.SetDock(tabBarBorder, Dock.Top);
        root.Children.Add(tabBarBorder);

        var panels = new Grid();
        root.Children.Add(panels);

        AddTab(tabBar, panels, "🌐  Recursos da Web",
            new WebResourcesPanelBuilder(vm, http, auth, vault, vaultService).Build());
        AddTab(tabBar, panels, "🔎  Busca de dependências",
            new DependencySearchPanelBuilder(dependencyVm).Build());
        AddTab(tabBar, panels, "⚡  Fluxos",
            new FlowsPanelBuilder(flowsVm).Build());

        ActivateTab(0);
        Content = root;
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  LAYOUT
    // ══════════════════════════════════════════════════════════════════════════

    private static UIElement BuildHeader()
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 20) };

        stack.Children.Add(new TextBlock
        {
            Text = "🛠️  Ferramentas",
            FontSize = 22,
            FontWeight = FontWeights.Bold,
            Foreground = ToolsTheme.Brush(ToolsTheme.Text),
        });

        stack.Children.Add(new TextBlock
        {
            Text = "Utilitários para interagir diretamente com ambientes Dynamics 365 / Power Platform.",
            FontSize = 12,
            Foreground = ToolsTheme.Brush(ToolsTheme.TextMuted),
            Margin = new Thickness(0, 4, 0, 0),
        });

        return stack;
    }

    private void AddTab(Panel tabBar, Panel panels, string title, UIElement content)
    {
        var index = _tabs.Count;
        var tab = ToolsUiFactory.TabButton(title, active: false);
        tab.Click += (_, _) => ActivateTab(index);
        tabBar.Children.Add(tab);

        var panel = new Border { Visibility = Visibility.Collapsed, Child = content };
        panels.Children.Add(panel);

        _tabs.Add((tab, panel));
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  TAB SWITCHING
    // ══════════════════════════════════════════════════════════════════════════

    private void ActivateTab(int index)
    {
        for (var i = 0; i < _tabs.Count; i++)
        {
            var active = i == index;
            _tabs[i].Panel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            ToolsUiFactory.SetTabActive(_tabs[i].Tab, active);
        }
    }
}
