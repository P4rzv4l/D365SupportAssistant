// =============================================================================
//  ModernUi.cs — Peças do visual novo (o da Busca de dependências), usadas por
//  todas as telas: barra de comando arredondada, chips, cartões em lista,
//  painel de detalhe, estado vazio e barra de progresso.
// =============================================================================

using D365Assistant.Views.Theme;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace D365Assistant.Views.Tools.Components;

public static class ModernUi
{
    public const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";
    public const string MonoFont = "Cascadia Mono, Consolas";

    // ── Texto e ícones ────────────────────────────────────────────────────────

    public static TextBlock Icon(string glyph, double size, Color color) => new()
    {
        Text = glyph,
        FontFamily = new FontFamily(IconFont),
        FontSize = size,
        Foreground = AppTheme.Brush(color),
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static TextBlock Hint(string text, double size = 11.5) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = AppTheme.Brush(AppTheme.TextMuted),
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>Título de seção dentro de um painel.</summary>
    public static TextBlock Title(string text, double size = 15) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = FontWeights.SemiBold,
        Foreground = AppTheme.Brush(AppTheme.Text),
        Margin = new Thickness(0, 0, 0, 4),
        TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>Linha de status ligada ao ViewModel (ou texto fixo quando binding é null).</summary>
    public static TextBlock Status(string? binding = null, string text = "")
    {
        var t = new TextBlock { Text = text, FontSize = 13, Foreground = AppTheme.Brush(AppTheme.TextSub), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        if (binding is not null) t.SetBinding(TextBlock.TextProperty, ToolsUiFactory.Bind(binding));
        return t;
    }

    // ── Campos ────────────────────────────────────────────────────────────────

    /// <summary>Campo sem borda (vai dentro de uma CommandBar), com texto de exemplo apagado.</summary>
    public static TextBox Borderless(string? binding, string placeholder, double size = 14, Action? onEnter = null)
    {
        var tb = new TextBox
        {
            Template = BareTextBox,
            BorderThickness = new Thickness(0),
            Foreground = AppTheme.Brush(AppTheme.Text),
            CaretBrush = AppTheme.Brush(AppTheme.Text),
            FontSize = size,
            Padding = new Thickness(0, 2, 0, 2),
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = placeholder,
        };
        if (binding is not null)
            tb.SetBinding(TextBox.TextProperty, ToolsUiFactory.Bind(binding, twoWay: true, trigger: UpdateSourceTrigger.PropertyChanged));
        if (onEnter is not null)
            tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) onEnter(); };
        Placeholder(tb, placeholder);
        return tb;
    }

    /// <summary>Texto apagado por baixo da caixa, some quando há conteúdo.</summary>
    public static void Placeholder(TextBox tb, string text)
    {
        var hint = new VisualBrush
        {
            Stretch = Stretch.None,
            AlignmentX = AlignmentX.Left,
            Visual = new TextBlock { Text = text, FontSize = tb.FontSize, Foreground = AppTheme.Brush(AppTheme.TextMuted) },
        };
        void Update() => tb.Background = tb.Text.Length == 0 ? hint : Brushes.Transparent;
        tb.TextChanged += (_, _) => Update();
        tb.Loaded += (_, _) => Update();
    }

    /// <summary>Linha "ícone + campo" para pôr abaixo do campo principal da CommandBar.</summary>
    public static DockPanel SubField(string glyph, TextBox box)
    {
        box.FontSize = 12.5;
        box.Foreground = AppTheme.Brush(AppTheme.TextSub);
        var icon = Icon(glyph, 12, AppTheme.TextMuted);
        icon.Margin = new Thickness(0, 0, 8, 0);
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        row.Children.Add(icon);
        row.Children.Add(box);
        return row;
    }

    /// <summary>Rótulo pequeno em cima de um controle (formulários).</summary>
    public static StackPanel Field(string label, UIElement control, double bottom = 14)
    {
        var l = new TextBlock { Text = label, FontSize = 12, Foreground = AppTheme.Brush(AppTheme.TextSub), Margin = new Thickness(2, 0, 0, 6) };
        return new StackPanel { Margin = new Thickness(0, 0, 0, bottom), Children = { l, control } };
    }

    // ── Barra de comando ─────────────────────────────────────────────────────

    /// <summary>
    /// Caixa grande arredondada: ícone à esquerda, campos no meio e ações à direita.
    /// A borda acende quando qualquer campo de dentro tem foco.
    /// </summary>
    public static Border CommandBar(string glyph, UIElement fields, UIElement? actions = null)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = Icon(glyph, 18, AppTheme.TextSub);
        icon.Margin = new Thickness(4, 6, 14, 0);
        icon.VerticalAlignment = VerticalAlignment.Top;
        grid.Children.Add(icon);
        Grid.SetColumn(fields, 1);
        grid.Children.Add(fields);
        if (actions is FrameworkElement a)
        {
            a.VerticalAlignment = VerticalAlignment.Center;
            a.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(a, 2);
            grid.Children.Add(a);
        }

        var box = new Border
        {
            Background = AppTheme.Brush(AppTheme.Surface),
            BorderBrush = AppTheme.Brush(AppTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(20, 16, 14, 14),
            Child = grid,
        };
        box.IsKeyboardFocusWithinChanged += (_, _) =>
            box.BorderBrush = AppTheme.Brush(box.IsKeyboardFocusWithin ? AppTheme.Accent : AppTheme.Border);
        return box;
    }

    /// <summary>Botão redondo de ícone (ação principal da CommandBar).</summary>
    public static Button RoundButton(string glyph, string tip, Color? bg = null) => new()
    {
        Content = Icon(glyph, 15, Colors.White),
        ToolTip = tip,
        Width = 40,
        Height = 40,
        Background = AppTheme.Brush(bg ?? AppTheme.Primary),
        Cursor = Cursors.Hand,
        Template = RoundTemplate,
    };

    /// <summary>Botão redondo que vira "parar" enquanto isBusy for true.</summary>
    public static Grid GoStop(string glyph, string tip, ICommand go, ICommand stop, string isBusy)
    {
        var g = RoundButton(glyph, tip);
        g.Command = go;
        g.SetBinding(UIElement.VisibilityProperty, ToolsUiFactory.Bind(isBusy, converter: new BoolToCollapsed(true)));
        var s = RoundButton("", "Cancelar", AppTheme.Surface3);
        s.Command = stop;
        s.SetBinding(UIElement.VisibilityProperty, ToolsUiFactory.Bind(isBusy, converter: new BoolToCollapsed(false)));
        return new Grid { Children = { g, s } };
    }

    /// <summary>Botão secundário discreto (exportar, copiar...).</summary>
    public static Button Secondary(string text, string? glyph = null)
    {
        var b = ToolsUiFactory.ActionButton(text, AppTheme.Surface3);
        b.FontWeight = FontWeights.Normal;
        b.Padding = new Thickness(14, 7, 14, 7);
        if (glyph is not null)
        {
            var icon = Icon(glyph, 12, Colors.White);
            icon.Margin = new Thickness(0, 0, 8, 0);
            b.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, new TextBlock { Text = text } } };
        }
        return b;
    }

    public static Button Primary(string text)
    {
        var b = ToolsUiFactory.ActionButton(text, AppTheme.Primary);
        b.Padding = new Thickness(18, 8, 18, 8);
        return b;
    }

    public static StackPanel Row(double gap, params UIElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < items.Length; i++)
        {
            if (i > 0 && items[i] is FrameworkElement fe) fe.Margin = new Thickness(gap, fe.Margin.Top, fe.Margin.Right, fe.Margin.Bottom);
            p.Children.Add(items[i]);
        }
        return p;
    }

    // ── Chips ─────────────────────────────────────────────────────────────────

    public static ToggleButton Chip(string text, string? binding = null)
    {
        var chip = new ToggleButton { Content = text, Template = ChipTemplate, Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand, FontSize = 12 };
        if (binding is not null)
            chip.SetBinding(ToggleButton.IsCheckedProperty, ToolsUiFactory.Bind(binding, twoWay: true));
        return chip;
    }

    /// <summary>Chips de escolha única (abas, filtros). onPick recebe o índice.</summary>
    public static WrapPanel ChipGroup(IReadOnlyList<string> options, int selected, Action<int> onPick, WrapPanel? into = null)
    {
        var panel = into ?? new WrapPanel();
        panel.Children.Clear();
        for (var i = 0; i < options.Count; i++)
        {
            var idx = i;
            var chip = Chip(options[i]);
            chip.IsChecked = i == selected;
            chip.Click += (_, _) =>
            {
                foreach (ToggleButton c in panel.Children) c.IsChecked = c == chip;
                onPick(idx);
            };
            panel.Children.Add(chip);
        }
        return panel;
    }

    // ── Painéis ───────────────────────────────────────────────────────────────

    public static Border Panel(UIElement? child = null, double padding = 20) => new()
    {
        Background = AppTheme.Brush(AppTheme.Surface),
        BorderBrush = AppTheme.Brush(AppTheme.Border),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(16),
        Padding = new Thickness(padding),
        Child = child,
    };

    /// <summary>Grade/lista dentro de um painel arredondado (as bordas da grade somem).</summary>
    public static Border TablePanel(Control table)
    {
        table.BorderThickness = new Thickness(0);
        table.Background = Brushes.Transparent;
        var p = Panel(table, 6);
        p.Padding = new Thickness(8, 6, 8, 6);
        return p;
    }

    /// <summary>Linha de topo de resultados: status à esquerda, ações à direita.</summary>
    public static DockPanel Header(UIElement status, params UIElement[] actions)
    {
        var d = new DockPanel { Margin = new Thickness(2, 0, 0, 10), LastChildFill = true };
        var right = Row(8, actions);
        DockPanel.SetDock(right, Dock.Right);
        d.Children.Add(right);
        d.Children.Add(status);
        return d;
    }

    public static ProgressBar BusyBar(string isBusy)
    {
        var bar = new ProgressBar { IsIndeterminate = true, Height = 2, Margin = new Thickness(0, 0, 0, 10), Foreground = AppTheme.Brush(AppTheme.Accent), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        bar.SetBinding(UIElement.VisibilityProperty, ToolsUiFactory.Bind(isBusy, converter: new BoolToCollapsed(false)));
        return bar;
    }

    public static StackPanel EmptyState(string glyph, string text)
    {
        var icon = Icon(glyph, 34, AppTheme.Border2);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        return new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false,
            Children =
            {
                icon,
                new TextBlock { Text = text, FontSize = 13, Foreground = AppTheme.Brush(AppTheme.TextMuted), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0), MaxWidth = 360 },
            },
        };
    }

    /// <summary>Põe o estado vazio por cima de `content` enquanto `isEmpty()` for true.</summary>
    public static Grid WithEmpty(UIElement content, UIElement empty, Func<bool> isEmpty, System.Collections.Specialized.INotifyCollectionChanged? source = null)
    {
        void Update()
        {
            var e = isEmpty();
            empty.Visibility = e ? Visibility.Visible : Visibility.Collapsed;
            content.Visibility = e ? Visibility.Hidden : Visibility.Visible;
        }
        if (source is not null) source.CollectionChanged += (_, _) => Update();
        Update();
        var g = new Grid { Children = { content, empty } };
        g.Tag = (Action)Update; // quem não tem coleção observável chama Refresh(g)
        return g;
    }

    public static void Refresh(Grid withEmpty) => (withEmpty.Tag as Action)?.Invoke();

    /// <summary>Duas colunas: conteúdo principal (3*) e painel lateral (2*).</summary>
    public static Grid Split(UIElement main, UIElement side, double sideMin = 280, double ratio = 0.66)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - ratio, GridUnitType.Star), MinWidth = sideMin });
        g.Children.Add(main);
        if (side is FrameworkElement fe) fe.Margin = new Thickness(14, 0, 0, 0);
        Grid.SetColumn(side, 1);
        g.Children.Add(side);
        return g;
    }

    /// <summary>Página padrão: topo fixo e corpo que ocupa o resto.</summary>
    public static DockPanel Page(object? dataContext, UIElement body, params UIElement[] top)
    {
        var root = new DockPanel { DataContext = dataContext };
        var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
        foreach (var t in top) stack.Children.Add(t);
        DockPanel.SetDock(stack, Dock.Top);
        root.Children.Add(stack);
        root.Children.Add(body);
        return root;
    }

    // ── Lista de cartões ──────────────────────────────────────────────────────

    /// <summary>Lista vertical de cartões arredondados, com hover e seleção.</summary>
    public static ListBox CardList(DataTemplate template, System.Collections.IEnumerable? items = null)
    {
        var list = new ListBox
        {
            ItemTemplate = template,
            ItemContainerStyle = CardContainer,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        if (items is not null) list.ItemsSource = items;
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel);
        return list;
    }

    /// <summary>
    /// Modelo de cartão: selo (opcional, colorido por valor), título, texto à direita
    /// e uma linha de baixo. Os nomes são caminhos de binding do item.
    /// </summary>
    public static DataTemplate CardTemplate(string title, string? badge = null, string? right = null, string? sub = null,
        IEnumerable<(string Value, Color Color)>? badgeColors = null, bool monoSub = false, double badgeWidth = 0)
    {
        string B(string path) => "{Binding " + path + "}";
        var badgeXaml = badge is null ? "" : $"""
            <Border x:Name="Badge" CornerRadius="8" Padding="8,3,8,3" MinWidth="{badgeWidth}" VerticalAlignment="Top" Margin="0,1,14,0" Background="{Hex(AppTheme.Surface3)}">
                <TextBlock x:Name="BadgeText" Text="{B(badge)}" HorizontalAlignment="Center" FontSize="11" FontWeight="SemiBold" Foreground="{Hex(AppTheme.TextSub)}"/>
            </Border>
            """;
        var rightXaml = right is null ? "" : $"""<TextBlock DockPanel.Dock="Right" Text="{B(right)}" FontSize="12" Foreground="{Hex(AppTheme.TextMuted)}" Margin="12,0,0,0"/>""";
        var subXaml = sub is null ? "" : $"""<TextBlock Text="{B(sub)}" {(monoSub ? $"FontFamily=\"{MonoFont}\" FontSize=\"11.5\"" : "FontSize=\"12\"")} Foreground="{Hex(AppTheme.TextSub)}" TextTrimming="CharacterEllipsis" Margin="0,5,0,0"/>""";
        var triggers = badge is null || badgeColors is null ? "" : "<DataTemplate.Triggers>" + string.Concat(badgeColors.Select(k => $"""
            <DataTrigger Binding="{B(badge)}" Value="{k.Value}">
                <Setter TargetName="Badge" Property="Background" Value="#33{k.Color.R:X2}{k.Color.G:X2}{k.Color.B:X2}"/>
                <Setter TargetName="BadgeText" Property="Foreground" Value="{Hex(k.Color)}"/>
            </DataTrigger>
            """)) + "</DataTemplate.Triggers>";

        return Xaml<DataTemplate>($"""
            <DataTemplate {Ns}>
                <Grid Margin="16,12,16,12">
                    <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
                    {badgeXaml}
                    <StackPanel Grid.Column="1">
                        <DockPanel>
                            {rightXaml}
                            <TextBlock Text="{B(title)}" FontSize="13.5" FontWeight="SemiBold" Foreground="{Hex(AppTheme.Text)}" TextTrimming="CharacterEllipsis"/>
                        </DockPanel>
                        {subXaml}
                    </StackPanel>
                </Grid>
                {triggers}
            </DataTemplate>
            """);
    }

    // ── Painel de detalhe ─────────────────────────────────────────────────────

    /// <summary>Painel lateral: título, linha de contexto e texto completo com botão de copiar.</summary>
    public sealed class DetailPane
    {
        private readonly TextBlock _title = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = AppTheme.Brush(AppTheme.Text), TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _meta = new() { FontSize = 12, Foreground = AppTheme.Brush(AppTheme.TextSub), Margin = new Thickness(0, 4, 0, 12), TextWrapping = TextWrapping.Wrap };
        private readonly TextBox _text = new()
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily(MonoFont),
            FontSize = 12,
            Background = AppTheme.Brush(AppTheme.Bg),
            Foreground = AppTheme.Brush(AppTheme.Text),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(12),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        private readonly DockPanel _content = new() { Visibility = Visibility.Collapsed };
        private readonly TextBlock _placeholder;
        public Border Root { get; }

        public DetailPane(string placeholder)
        {
            var copy = Secondary("Copiar", "");
            copy.HorizontalAlignment = HorizontalAlignment.Left;
            copy.Margin = new Thickness(0, 12, 0, 0);
            copy.Click += (_, _) => { if (_text.Text.Length > 0) Clipboard.SetText(_text.Text); };
            DockPanel.SetDock(_title, Dock.Top); _content.Children.Add(_title);
            DockPanel.SetDock(_meta, Dock.Top); _content.Children.Add(_meta);
            DockPanel.SetDock(copy, Dock.Bottom); _content.Children.Add(copy);
            _content.Children.Add(_text);
            _placeholder = new TextBlock
            {
                Text = placeholder,
                FontSize = 12,
                Foreground = AppTheme.Brush(AppTheme.TextMuted),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
            };
            Root = Panel(new Grid { Children = { _placeholder, _content } });
        }

        public void Show(string title, string meta, string text)
        {
            _title.Text = title;
            _meta.Text = meta;
            _meta.Visibility = meta.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            _text.Text = text;
            _content.Visibility = Visibility.Visible;
            _placeholder.Visibility = Visibility.Collapsed;
        }

        public void Clear()
        {
            _content.Visibility = Visibility.Collapsed;
            _placeholder.Visibility = Visibility.Visible;
        }
    }

    // ── Conversores e XAML ────────────────────────────────────────────────────

    /// <summary>bool → Collapsed. whenTrue: some quando o valor é true.</summary>
    public sealed class BoolToCollapsed(bool whenTrue) : IValueConverter
    {
        public object Convert(object value, Type t, object p, System.Globalization.CultureInfo c) =>
            value is bool b && b == whenTrue ? Visibility.Collapsed : Visibility.Visible;
        public object ConvertBack(object value, Type t, object p, System.Globalization.CultureInfo c) => throw new NotSupportedException();
    }

    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static T Xaml<T>(string xaml) => (T)XamlReader.Parse(xaml);

    public const string Ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";

    // Caixa sem moldura: o estilo global de TextBox desenha borda arredondada própria.
    private static readonly ControlTemplate BareTextBox = Xaml<ControlTemplate>($"""
        <ControlTemplate TargetType="TextBox" {Ns}>
            <Border Background="{"{"}TemplateBinding Background{"}"}" Padding="{"{"}TemplateBinding Padding{"}"}">
                <ScrollViewer x:Name="PART_ContentHost" Focusable="False" HorizontalScrollBarVisibility="Hidden" VerticalScrollBarVisibility="Hidden"/>
            </Border>
        </ControlTemplate>
        """);

    private static readonly ControlTemplate RoundTemplate = Xaml<ControlTemplate>($"""
        <ControlTemplate TargetType="Button" {Ns}>
            <Border x:Name="Bd" Background="{"{"}TemplateBinding Background{"}"}" CornerRadius="20">
                <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
            </Border>
            <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Bd" Property="Opacity" Value="0.85"/></Trigger>
                <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Bd" Property="Opacity" Value="0.4"/></Trigger>
            </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    private static readonly ControlTemplate ChipTemplate = Xaml<ControlTemplate>($"""
        <ControlTemplate TargetType="ToggleButton" {Ns}>
            <Border x:Name="Bd" Background="Transparent" BorderBrush="{Hex(AppTheme.Border2)}" BorderThickness="1" CornerRadius="14" Padding="12,5,12,5">
                <ContentPresenter x:Name="Cp" TextElement.Foreground="{Hex(AppTheme.TextSub)}" VerticalAlignment="Center"/>
            </Border>
            <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Bd" Property="Background" Value="{Hex(AppTheme.RowHover)}"/></Trigger>
                <Trigger Property="IsChecked" Value="True">
                    <Setter TargetName="Bd" Property="Background" Value="{Hex(AppTheme.RowSelected)}"/>
                    <Setter TargetName="Bd" Property="BorderBrush" Value="{Hex(AppTheme.Accent)}"/>
                    <Setter TargetName="Cp" Property="TextElement.Foreground" Value="{Hex(AppTheme.Text)}"/>
                </Trigger>
            </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    private static readonly Style CardContainer = Xaml<Style>($"""
        <Style TargetType="ListBoxItem" {Ns}>
            <Setter Property="Margin" Value="0,0,0,8"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="ListBoxItem">
                        <Border x:Name="Bd" Background="{Hex(AppTheme.Surface)}" BorderBrush="{Hex(AppTheme.Border)}" BorderThickness="1" CornerRadius="14">
                            <ContentPresenter/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Bd" Property="Background" Value="{Hex(AppTheme.RowHover)}"/></Trigger>
                            <Trigger Property="IsSelected" Value="True">
                                <Setter TargetName="Bd" Property="Background" Value="{Hex(AppTheme.RowSelected)}"/>
                                <Setter TargetName="Bd" Property="BorderBrush" Value="{Hex(AppTheme.Accent)}"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
        """);
}
