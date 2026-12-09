// =============================================================================
//  AIView.cs
// =============================================================================

using D365Assistant.Views.Theme;
using D365Assistant.Core.Models;
using D365Assistant.Core.Models.Alerts;
using D365Assistant.Core.Models.Incident;
using D365Assistant.ViewModels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace D365Assistant.Views;

public partial class AIView : Page
{
    private readonly AIViewModel _vm;

    public AIView(AIViewModel vm)
    {
        _vm = vm;
        DataContext = _vm;
        Title = "Análise com IA";
        Background = AppTheme.Brush(AppTheme.Bg);

        var dock = new DockPanel { Margin = new Thickness(20) };

        // Header
        var hdr = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        DockPanel.SetDock(hdr, Dock.Top);
        dock.Children.Add(hdr);

        // Status Gemini
        var statusBar = new Border
        {
            Background = AppTheme.Brush(AppTheme.Surface),
            BorderBrush = AppTheme.Brush(AppTheme.Border),
            BorderThickness = new Thickness(1, 1, 1, 1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 10, 0, 0),
            Margin = new Thickness(0, 0, 0, 12),
        };
        var statusLbl = new TextBlock { FontSize = 12 };
        var statusBinding = new System.Windows.Data.Binding("StatusText") { Source = _vm };
        statusLbl.SetBinding(TextBlock.TextProperty, statusBinding);
        var statusColorBinding = new System.Windows.Data.Binding("StatusColor")
        {
            Source = _vm,
            Converter = new ColorStringToBrushConverter()
        };
        statusLbl.SetBinding(TextBlock.ForegroundProperty, statusColorBinding);
        statusBar.Child = statusLbl;
        DockPanel.SetDock(statusBar, Dock.Top);
        dock.Children.Add(statusBar);

        // Input card
        var inputCard = new Border
        {
            Background = AppTheme.Brush(AppTheme.Surface),
            BorderBrush = AppTheme.Brush(AppTheme.Border),
            BorderThickness = new Thickness(1, 1, 1, 1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 12, 0, 0),
            Margin = new Thickness(0, 0, 0, 12),
        };
        var inputRow = new Grid();
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        inputRow.Children.Add(new TextBlock
        {
            Text = "Ticket  ",
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.TextSub),
            VerticalAlignment = VerticalAlignment.Center,
        });

        var ticketInput = new TextBox
        {
            Background = AppTheme.Brush(AppTheme.Bg),
            Foreground = AppTheme.Brush(AppTheme.Text),
            BorderBrush = AppTheme.Brush(AppTheme.Border),
            BorderThickness = new Thickness(1, 1, 1, 1),
            FontSize = 13,
            Padding = new Thickness(10, 7, 10, 7),
        };
        var ticketBinding = new System.Windows.Data.Binding("TicketInput")
        {
            Source = _vm,
            Mode = System.Windows.Data.BindingMode.TwoWay,
            UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged,
        };
        ticketInput.SetBinding(TextBox.TextProperty, ticketBinding);
        ticketInput.KeyDown += (_, e) => { if (e.Key == Key.Enter) _vm.AnalyzeCommand.Execute(null); };
        Grid.SetColumn(ticketInput, 1);
        inputRow.Children.Add(ticketInput);

        var analyzeBtn = new Button
        {
            Content = "🤖  Analisar",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Background = AppTheme.Brush(AppTheme.Purple),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Padding = new Thickness(16, 8, 16, 8),
            Margin = new Thickness(8, 0, 0, 0),
            Command = _vm.AnalyzeCommand,
        };
        Grid.SetColumn(analyzeBtn, 2);
        inputRow.Children.Add(analyzeBtn);
        inputCard.Child = inputRow;

        DockPanel.SetDock(inputCard, Dock.Top);
        dock.Children.Add(inputCard);

        // Resultado
        var resultGrid = new Grid();
        resultGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        resultGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        resultGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Análise (esquerda)
        var analysisCard = new Border
        {
            Background = AppTheme.Brush(AppTheme.Surface),
            BorderBrush = AppTheme.Brush(AppTheme.Border),
            BorderThickness = new Thickness(1, 1, 1, 1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16),
        };
        var analysisInner = new DockPanel();
        analysisInner.Children.Add(new TextBlock
        {
            Text = "Análise",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.Text),
            Margin = new Thickness(0, 0, 0, 8),
        });
        DockPanel.SetDock(analysisInner.Children[0], Dock.Top);

        var analysisText = new TextBox
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            Background = Brushes.Transparent,
            Foreground = AppTheme.Brush(AppTheme.Text),
            BorderThickness = new Thickness(0),
            FontSize = 12,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var analysisBinding = new System.Windows.Data.Binding("AnalysisMarkdown") { Source = _vm };
        analysisText.SetBinding(TextBox.TextProperty, analysisBinding);
        analysisInner.Children.Add(analysisText);
        analysisCard.Child = analysisInner;
        Grid.SetColumn(analysisCard, 0);
        resultGrid.Children.Add(analysisCard);

        // Resposta sugerida (direita)
        var responseCard = new Border
        {
            Background = AppTheme.Brush(AppTheme.Surface),
            BorderBrush = AppTheme.Brush(AppTheme.Border),
            BorderThickness = new Thickness(1, 1, 1, 1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16),
        };
        var responseInner = new DockPanel();

        var respHdr = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        respHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        respHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        respHdr.Children.Add(new TextBlock
        {
            Text = "Resposta Sugerida",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.Text),
        });
        var copyBtn = new Button
        {
            Content = "📋 Copiar",
            FontSize = 11,
            Background = AppTheme.Brush(AppTheme.Surface2),
            Foreground = AppTheme.Brush(AppTheme.TextSub),
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Padding = new Thickness(10, 4, 10, 4),
            Command = _vm.CopyResponseCommand,
        };
        Grid.SetColumn(copyBtn, 1);
        respHdr.Children.Add(copyBtn);
        DockPanel.SetDock(respHdr, Dock.Top);
        responseInner.Children.Add(respHdr);

        var responseText = new TextBox
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            Background = Brushes.Transparent,
            Foreground = AppTheme.Brush(AppTheme.Text),
            BorderThickness = new Thickness(0),
            FontSize = 12,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var responseBinding = new System.Windows.Data.Binding("SuggestedResponse") { Source = _vm };
        responseText.SetBinding(TextBox.TextProperty, responseBinding);
        responseInner.Children.Add(responseText);
        responseCard.Child = responseInner;
        Grid.SetColumn(responseCard, 2);
        resultGrid.Children.Add(responseCard);

        dock.Children.Add(resultGrid);
        Content = dock;
    }
}

