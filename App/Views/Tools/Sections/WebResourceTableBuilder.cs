// =============================================================================
//  WebResourceTableBuilder.cs — Lista de Web Resources em cartões: selo do
//  tipo, nome lógico e nome de exibição, solução e data à direita.
// =============================================================================

using D365Assistant.Core.Models.WebResource;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfBorder = System.Windows.Controls.Border;

namespace D365Assistant.Views.Tools.Sections;

public sealed class WebResourceTableBuilder(Action<WebResource> onSelect)
{
    private readonly Dictionary<string, WpfBorder> _rowMap = [];
    private WpfBorder? _selectedRow;
    private StackPanel? _body;

    public UIElement Build()
    {
        _body = new StackPanel();
        return new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _body,
        };
    }

    public void Populate(IEnumerable<WebResource> items, WebResource? keepSelected = null)
    {
        if (_body == null) return;
        _body.Children.Clear();
        _rowMap.Clear();
        _selectedRow = null;

        foreach (var item in items)
        {
            var row = BuildRow(item);
            _rowMap[item.WebResourceId] = row;
            _body.Children.Add(row);
        }

        if (keepSelected != null && _rowMap.TryGetValue(keepSelected.WebResourceId, out var sel))
            Highlight(sel);
    }

    private WpfBorder BuildRow(WebResource item)
    {
        var row = new WpfBorder
        {
            Background = AppTheme.Brush(AppTheme.Surface),
            BorderBrush = AppTheme.Brush(AppTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, 0, 0, 8),
            Cursor = Cursors.Hand,
        };
        row.MouseEnter += (_, _) => { if (row != _selectedRow) row.Background = AppTheme.Brush(AppTheme.RowHover); };
        row.MouseLeave += (_, _) => { if (row != _selectedRow) row.Background = AppTheme.Brush(AppTheme.Surface); };
        row.MouseLeftButtonUp += (_, _) => { Highlight(row); onSelect(item); };

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Child = g;

        var color = TypeColor(item.TypeCode);
        g.Children.Add(Badge(item.TypeLabel, color, 52));

        var names = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        names.Children.Add(new TextBlock { Text = item.Name, FontSize = 13, FontFamily = new FontFamily(ModernUi.MonoFont), FontWeight = FontWeights.SemiBold, Foreground = AppTheme.Brush(AppTheme.Text), TextTrimming = TextTrimming.CharacterEllipsis });
        if (!string.IsNullOrWhiteSpace(item.DisplayName) && item.DisplayName != item.Name)
            names.Children.Add(new TextBlock { Text = item.DisplayName, FontSize = 12, Foreground = AppTheme.Brush(AppTheme.TextSub), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) });
        Grid.SetColumn(names, 1);
        g.Children.Add(names);

        var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(Badge(item.IsManaged ? "Gerenciado" : "Não gerenciado", item.IsManaged ? AppTheme.TextSub : AppTheme.Green, 0, HorizontalAlignment.Right));
        right.Children.Add(new TextBlock { Text = item.ModifiedOnFormatted, FontSize = 11.5, Foreground = AppTheme.Brush(AppTheme.TextMuted), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) });
        Grid.SetColumn(right, 2);
        g.Children.Add(right);
        return row;
    }

    private void Highlight(WpfBorder row)
    {
        if (_selectedRow is not null)
        {
            _selectedRow.Background = AppTheme.Brush(AppTheme.Surface);
            _selectedRow.BorderBrush = AppTheme.Brush(AppTheme.Border);
        }
        _selectedRow = row;
        row.Background = AppTheme.Brush(AppTheme.RowSelected);
        row.BorderBrush = AppTheme.Brush(AppTheme.Accent);
    }

    private static WpfBorder Badge(string text, Color color, double minWidth, HorizontalAlignment align = HorizontalAlignment.Left) => new()
    {
        Background = AppTheme.AlphaBrush(color, 0x33),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(8, 3, 8, 3),
        MinWidth = minWidth,
        VerticalAlignment = VerticalAlignment.Top,
        HorizontalAlignment = align,
        Margin = new Thickness(0, 1, 0, 0),
        Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(color), HorizontalAlignment = HorizontalAlignment.Center },
    };

    private static Color TypeColor(int code) => code switch
    {
        1 => AppTheme.Blue,
        2 => AppTheme.Purple,
        3 => AppTheme.Yellow,
        11 => AppTheme.Green,
        _ => AppTheme.TextSub,
    };
}
