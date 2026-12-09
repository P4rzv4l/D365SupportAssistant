// =============================================================================
//  AlertsView.cs — alertas gerados pelo monitoramento de chamados
// =============================================================================

using D365Assistant.Core.Models.Alerts;
using D365Assistant.ViewModels;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace D365Assistant.Views;

public partial class AlertsView : Page
{
    private readonly AlertsViewModel _vm;
    private readonly StackPanel _list = new();
    private readonly TextBlock _count = ModernUi.Status();
    private readonly Grid _body;

    public AlertsView(AlertsViewModel vm)
    {
        _vm = vm;
        Title = "Alertas";
        Background = AppTheme.Brush(AppTheme.Bg);

        var clear = ModernUi.Secondary("Limpar", "");
        clear.Click += (_, _) => { _vm.ClearCommand.Execute(null); RenderAlerts(); };

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list };
        _body = ModernUi.WithEmpty(scroll,
            ModernUi.EmptyState("", "Nenhum alerta. Eles aparecem aqui quando um chamado novo chega ou um prazo aperta."),
            () => _vm.Alerts.Count == 0, _vm.Alerts);

        var page = ModernUi.Page(vm, _body, ModernUi.Header(_count, clear));
        page.Margin = new Thickness(32, 12, 32, 24);
        Content = page;

        _vm.Alerts.CollectionChanged += (_, _) => Dispatcher.Invoke(RenderAlerts);
        RenderAlerts();
    }

    private void RenderAlerts()
    {
        _list.Children.Clear();
        foreach (var alert in _vm.Alerts)
            _list.Children.Add(BuildAlertCard(alert));
        _count.Text = _vm.Alerts.Count == 1 ? "1 alerta" : $"{_vm.Alerts.Count} alertas";
        ModernUi.Refresh(_body);
    }

    private static Border BuildAlertCard(Alert alert)
    {
        var color = (Color)ColorConverter.ConvertFromString(alert.SeverityColor);

        var head = new DockPanel();
        var time = ModernUi.Hint(alert.GeneratedAt.ToLocalTime().ToString("HH:mm:ss"));
        DockPanel.SetDock(time, Dock.Right);
        head.Children.Add(time);
        head.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(color), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) },
                new Border
                {
                    Background = AppTheme.AlphaBrush(color, 0x26), CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 10, 0),
                    Child = new TextBlock { Text = alert.TypeLabel, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(color) },
                },
                new TextBlock { Text = alert.TicketNumber, FontSize = 12.5, FontFamily = new FontFamily("Cascadia Mono, Consolas"), Foreground = AppTheme.Brush(AppTheme.Blue), VerticalAlignment = VerticalAlignment.Center },
            },
        });

        var inner = new StackPanel { Children = { head } };
        inner.Children.Add(new TextBlock
        {
            Text = alert.Message,
            FontSize = 13.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = AppTheme.Brush(AppTheme.Text),
            Margin = new Thickness(18, 8, 0, 0),
        });
        if (!string.IsNullOrEmpty(alert.CustomerName))
        {
            var who = ModernUi.Hint($"{alert.CustomerName}  ·  prioridade {alert.PriorityScore}", 12);
            who.Margin = new Thickness(18, 4, 0, 0);
            inner.Children.Add(who);
        }

        return new Border
        {
            Background = AppTheme.Brush(AppTheme.Surface),
            BorderBrush = AppTheme.Brush(AppTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, 0, 0, 8),
            Child = inner,
        };
    }
}
