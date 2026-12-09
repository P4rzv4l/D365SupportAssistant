// =============================================================================
//  AlertsView.cs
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

public partial class AlertsView : Page
{
    private readonly AlertsViewModel _vm;
    private readonly StackPanel _list;

    public AlertsView(AlertsViewModel vm)
    {
        _vm = vm;
        Title = "Alertas";
        Background = AppTheme.Brush(AppTheme.Bg);

        var dock = new DockPanel { Margin = new Thickness(20) };

        // Header
        var hdr = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var clearBtn = new Button
        {
            Content = "Limpar",
            FontSize = 12,
            Cursor = Cursors.Hand,
            Background = AppTheme.Brush(AppTheme.Surface2),
            Foreground = AppTheme.Brush(AppTheme.TextSub),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(12, 6, 12, 6),
        };
        clearBtn.Click += (_, _) => { _vm.ClearCommand.Execute(null); _list?.Children.Clear(); };
        Grid.SetColumn(clearBtn, 1);
        hdr.Children.Add(clearBtn);
        DockPanel.SetDock(hdr, Dock.Top);
        dock.Children.Add(hdr);

        // Lista scrollável
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _list = new StackPanel();
        scroll.Content = _list;
        dock.Children.Add(scroll);

        // Observa novos alertas
        _vm.Alerts.CollectionChanged += (_, _) => RenderAlerts();
        RenderAlerts();
        Content = dock;
    }

    private void RenderAlerts()
    {
        _list.Children.Clear();
        foreach (var alert in _vm.Alerts)
            _list.Children.Add(BuildAlertCard(alert));
    }

    private static Border BuildAlertCard(Alert alert)
    {
        var borderColor = (Color)ColorConverter.ConvertFromString(alert.SeverityColor);
        var card = new Border
        {
            Background = AppTheme.Brush(AppTheme.Surface),
            BorderBrush = new SolidColorBrush(borderColor),
            BorderThickness = new Thickness(2, 1, 1, 1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 8),
        };

        var inner = new StackPanel();

        // Linha 1: tipo + ticket + tempo
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var typeTicket = new StackPanel { Orientation = Orientation.Horizontal };
        typeTicket.Children.Add(new TextBlock
        {
            Text = $"{alert.TypeLabel}  ",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(borderColor),
        });
        typeTicket.Children.Add(new TextBlock
        {
            Text = alert.TicketNumber,
            FontSize = 12,
            FontFamily = new FontFamily("Consolas"),
            Foreground = AppTheme.Brush(AppTheme.Blue),
        });
        Grid.SetColumn(typeTicket, 0);
        top.Children.Add(typeTicket);

        top.Children.Add(new TextBlock
        {
            Text = alert.GeneratedAt.ToLocalTime().ToString("HH:mm:ss"),
            FontSize = 11,
            Foreground = AppTheme.Brush(AppTheme.TextMuted),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        });
        Grid.SetColumn(top.Children[^1], 1);

        inner.Children.Add(top);
        inner.Children.Add(new TextBlock
        {
            Text = alert.Message,
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.Text),
            Margin = new Thickness(0, 4, 0, 2),
        });
        if (!string.IsNullOrEmpty(alert.CustomerName))
            inner.Children.Add(new TextBlock
            {
                Text = $"👤 {alert.CustomerName}  •  Score: {alert.PriorityScore}",
                FontSize = 11,
                Foreground = AppTheme.Brush(AppTheme.TextSub),
            });

        card.Child = inner;
        return card;
    }
}

