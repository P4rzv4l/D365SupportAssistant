// =============================================================================
//  AIView.cs — análise de um chamado com IA
// =============================================================================
// Caixa de busca com o número do chamado, status da IA logo abaixo e o
// resultado em dois painéis: análise e resposta sugerida.

using D365Assistant.ViewModels;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace D365Assistant.Views;

public partial class AIView : Page
{
    public AIView(AIViewModel vm)
    {
        DataContext = vm;
        Loaded += (_, _) => vm.RefreshConnection(); // a página fica em cache e a IA pode ter mudado em Configurações
        Title = "Análise com IA";
        Background = AppTheme.Brush(AppTheme.Bg);

        var ticket = ModernUi.Borderless("TicketInput", "Número do chamado, ex.: CAS-01234-ABCDE", 16,
            () => vm.AnalyzeCommand.Execute(null));
        var analyze = ModernUi.Primary("Analisar");
        analyze.Command = vm.AnalyzeCommand;
        var bar = ModernUi.CommandBar("", ticket, analyze);

        var status = ModernUi.Status("StatusText");
        status.SetBinding(TextBlock.ForegroundProperty, new Binding("StatusColor") { Converter = new ColorStringToBrushConverter() });
        status.Margin = new Thickness(8, 12, 0, 0);

        var copy = ModernUi.Secondary("Copiar", "");
        copy.Command = vm.CopyResponseCommand;

        var body = ModernUi.Split(
            ResultPanel("Análise", "AnalysisMarkdown"),
            ResultPanel("Resposta sugerida", "SuggestedResponse", copy),
            sideMin: 300, ratio: 0.5);

        var page = ModernUi.Page(vm, body, bar, status);
        page.Margin = new Thickness(32, 12, 32, 24);
        Content = page;
    }

    private static Border ResultPanel(string title, string binding, UIElement? action = null)
    {
        var text = new TextBox
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            Background = Brushes.Transparent,
            Foreground = AppTheme.Brush(AppTheme.Text),
            BorderThickness = new Thickness(0),
            FontSize = 13,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        text.SetBinding(TextBox.TextProperty, new Binding(binding) { Mode = BindingMode.OneWay });

        var dock = new DockPanel();
        var header = action is null ? ModernUi.Header(ModernUi.Title(title)) : ModernUi.Header(ModernUi.Title(title), action);
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);
        dock.Children.Add(text);
        return ModernUi.Panel(dock);
    }
}
