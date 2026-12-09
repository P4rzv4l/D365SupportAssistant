// =============================================================================
//  DependencySearchPanelBuilder.cs — Tela "Busca de dependências".
//  Barra de busca em destaque, lugares como chips, resultados em lista de
//  cartões filtrável por tipo e o trecho completo no painel ao lado.
// =============================================================================

using D365Assistant.Core.Services.Tools;
using D365Assistant.ViewModels;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace D365Assistant.Views.Tools.Sections;

public sealed class DependencySearchPanelBuilder(DependencySearchViewModel vm)
{
    private const string Fluent = "Segoe Fluent Icons, Segoe MDL2 Assets";

    /// <summary>Tipo → cor do selo; mesma ordem dos chips de filtro.</summary>
    private static readonly (string Kind, Color Color)[] Kinds =
    [
        ("Campo", AppTheme.Blue), ("Formulário", AppTheme.Purple), ("View", AppTheme.Green),
        ("Web Resource", AppTheme.Yellow), ("Workflow/Fluxo", AppTheme.Orange), ("Plugin Step", AppTheme.Red),
    ];

    private string? _kindFilter;
    private ICollectionView _view = null!;

    public UIElement Build()
    {
        _view = CollectionViewSource.GetDefaultView(vm.Results);
        _view.Filter = o => _kindFilter is null || ((DependencyHit)o).Kind == _kindFilter;

        var root = new DockPanel { DataContext = vm };
        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
        top.Children.Add(SearchBar());
        top.Children.Add(ScopeRow());
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(Results());
        return root;
    }

    // ── Busca ─────────────────────────────────────────────────────────────────

    /// <summary>Caixa grande arredondada: ícone, termo, ambiente e botão redondo.</summary>
    private UIElement SearchBar()
    {
        var term = Borderless(nameof(vm.SearchTerm), 16, "Nome de campo, tabela ou qualquer texto (ex.: cnpj, account)");
        var env = Borderless(nameof(vm.EnvironmentUrl), 12.5, "URL do ambiente, ex.: https://org.crm2.dynamics.com");
        env.Foreground = AppTheme.Brush(AppTheme.TextSub);

        var go = RoundButton("", "Buscar (Enter)", AppTheme.Primary);
        go.Command = vm.SearchCommand;
        go.SetBinding(UIElement.VisibilityProperty, ToolsUiFactory.Bind(nameof(vm.IsBusy), converter: new BoolToCollapsed(true)));
        var stop = RoundButton("", "Cancelar", AppTheme.Surface3);
        stop.Command = vm.CancelCommand;
        stop.SetBinding(UIElement.VisibilityProperty, ToolsUiFactory.Bind(nameof(vm.IsBusy), converter: new BoolToCollapsed(false)));

        var envRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var globe = Icon("", 12, AppTheme.TextMuted);
        globe.Margin = new Thickness(0, 0, 8, 0);
        envRow.Children.Add(globe);
        envRow.Children.Add(env);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var search = Icon("", 18, AppTheme.TextSub);
        search.Margin = new Thickness(4, 6, 14, 0);
        search.VerticalAlignment = VerticalAlignment.Top;
        grid.Children.Add(search);
        var fields = new StackPanel { Children = { term, envRow } };
        Grid.SetColumn(fields, 1);
        grid.Children.Add(fields);
        var buttons = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Children = { go, stop } };
        Grid.SetColumn(buttons, 2);
        grid.Children.Add(buttons);

        var box = new Border
        {
            Background = AppTheme.Brush(AppTheme.Surface),
            BorderBrush = AppTheme.Brush(AppTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(20, 16, 14, 14),
            Child = grid,
        };
        // A borda acende quando qualquer campo da caixa tem foco, como um campo só.
        box.IsKeyboardFocusWithinChanged += (_, _) =>
            box.BorderBrush = AppTheme.Brush(box.IsKeyboardFocusWithin ? AppTheme.Accent : AppTheme.Border);
        return box;
    }

    private TextBox Borderless(string binding, double size, string placeholder)
    {
        var tb = new TextBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = AppTheme.Brush(AppTheme.Text),
            FontSize = size,
            Padding = new Thickness(0, 2, 0, 2),
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = placeholder,
        };
        tb.SetBinding(TextBox.TextProperty, ToolsUiFactory.Bind(binding, twoWay: true, trigger: UpdateSourceTrigger.PropertyChanged));
        tb.KeyDown += (_, e) => { if (e.Key == Key.Enter && vm.SearchCommand.CanExecute(null)) vm.SearchCommand.Execute(null); };

        // Placeholder: texto apagado por baixo, some quando há conteúdo.
        var hint = new VisualBrush
        {
            Stretch = Stretch.None,
            AlignmentX = AlignmentX.Left,
            Visual = new TextBlock { Text = placeholder, FontSize = size, Foreground = AppTheme.Brush(AppTheme.TextMuted) },
        };
        void Update() => tb.Background = tb.Text.Length == 0 ? hint : Brushes.Transparent;
        tb.TextChanged += (_, _) => Update();
        tb.Loaded += (_, _) => Update();
        return tb;
    }

    /// <summary>Lugares onde procurar, como chips liga/desliga.</summary>
    private UIElement ScopeRow()
    {
        var row = new WrapPanel { Margin = new Thickness(6, 12, 0, 0) };
        var label = new TextBlock { Text = "Procurar em", FontSize = 12, Foreground = AppTheme.Brush(AppTheme.TextMuted), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 6) };
        row.Children.Add(label);
        row.Children.Add(Chip("Campos", nameof(vm.InFields)));
        row.Children.Add(Chip("Formulários", nameof(vm.InForms)));
        row.Children.Add(Chip("Views", nameof(vm.InViews)));
        row.Children.Add(Chip("Web Resources", nameof(vm.InWebResources)));
        row.Children.Add(Chip("Workflows e fluxos", nameof(vm.InWorkflows)));
        row.Children.Add(Chip("Plugin steps", nameof(vm.InPluginSteps)));
        row.Children.Add(new TextBlock
        {
            Text = "Somente leitura, com o seu login. Campos e Web Resources podem levar alguns minutos em ambientes grandes.",
            FontSize = 11,
            Foreground = AppTheme.Brush(AppTheme.TextMuted),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 6),
            TextWrapping = TextWrapping.Wrap,
        });
        return row;
    }

    private static ToggleButton Chip(string text, string? binding = null)
    {
        var chip = new ToggleButton { Content = text, Template = ChipTemplate, Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand, FontSize = 12 };
        if (binding is not null)
            chip.SetBinding(ToggleButton.IsCheckedProperty, ToolsUiFactory.Bind(binding, twoWay: true));
        return chip;
    }

    // ── Resultados ────────────────────────────────────────────────────────────

    private UIElement Results()
    {
        var dock = new DockPanel();

        // Status + filtros por tipo + exportar
        var header = new DockPanel { Margin = new Thickness(2, 0, 0, 10) };
        var export = ToolsUiFactory.ActionButton("Exportar Excel", AppTheme.Surface3);
        export.FontWeight = FontWeights.Normal;
        export.Padding = new Thickness(14, 6, 14, 6);
        export.Click += (_, _) => Export();
        DockPanel.SetDock(export, Dock.Right);
        header.Children.Add(export);

        var status = new TextBlock { FontSize = 13, Foreground = AppTheme.Brush(AppTheme.TextSub), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        status.SetBinding(TextBlock.TextProperty, ToolsUiFactory.Bind(nameof(vm.StatusText)));
        header.Children.Add(status);
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);

        var busy = new ProgressBar { IsIndeterminate = true, Height = 2, Margin = new Thickness(0, 0, 0, 10), Foreground = AppTheme.Brush(AppTheme.Accent), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        busy.SetBinding(UIElement.VisibilityProperty, ToolsUiFactory.Bind(nameof(vm.IsBusy), converter: new BoolToCollapsed(false)));
        DockPanel.SetDock(busy, Dock.Top);
        dock.Children.Add(busy);

        var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(filters, Dock.Top);
        dock.Children.Add(filters);
        vm.Results.CollectionChanged += (_, _) => RefreshFilters(filters);
        RefreshFilters(filters); // o VM é único: pode já ter resultados de antes

        // Lista de cartões + painel de detalhe
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 280 });

        var list = new ListBox
        {
            ItemsSource = _view,
            ItemTemplate = HitTemplate,
            ItemContainerStyle = HitContainer,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel);

        var empty = EmptyState();
        var listHost = new Grid { Children = { list, empty } };
        void UpdateEmpty() => empty.Visibility = vm.Results.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        vm.Results.CollectionChanged += (_, _) => UpdateEmpty();
        UpdateEmpty();
        body.Children.Add(listHost);

        var detail = Detail(list);
        Grid.SetColumn(detail, 1);
        body.Children.Add(detail);

        dock.Children.Add(body);
        return dock;
    }

    /// <summary>Um chip por tipo encontrado, com a contagem; clicar filtra a lista.</summary>
    private void RefreshFilters(WrapPanel panel)
    {
        panel.Children.Clear();
        if (vm.Results.Count == 0) { _kindFilter = null; return; }
        var counts = vm.Results.GroupBy(h => h.Kind).ToDictionary(g => g.Key, g => g.Count());
        var all = Chip($"Todos  {vm.Results.Count}");
        all.IsChecked = _kindFilter is null;
        all.Click += (_, _) => SetFilter(panel, null);
        panel.Children.Add(all);
        foreach (var (kind, _) in Kinds.Where(k => counts.ContainsKey(k.Kind)))
        {
            var chip = Chip($"{kind}  {counts[kind]}");
            chip.IsChecked = _kindFilter == kind;
            chip.Click += (_, _) => SetFilter(panel, kind);
            panel.Children.Add(chip);
        }
    }

    private void SetFilter(WrapPanel panel, string? kind)
    {
        _kindFilter = kind;
        _view.Refresh();
        RefreshFilters(panel);
    }

    private static UIElement EmptyState()
    {
        var text = new TextBlock
        {
            Text = "Os lugares onde o termo aparece vão surgir aqui.",
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.TextMuted),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 0),
        };
        var icon = Icon("", 34, AppTheme.Border2);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        return new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false,
            Children = { icon, text },
        };
    }

    /// <summary>Painel à direita: trecho completo do item selecionado, com cópia.</summary>
    private static UIElement Detail(ListBox list)
    {
        var title = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = AppTheme.Brush(AppTheme.Text), TextWrapping = TextWrapping.Wrap };
        var meta = new TextBlock { FontSize = 12, Foreground = AppTheme.Brush(AppTheme.TextSub), Margin = new Thickness(0, 4, 0, 12), TextWrapping = TextWrapping.Wrap };
        var snippet = new TextBox
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            Background = AppTheme.Brush(AppTheme.Bg),
            Foreground = AppTheme.Brush(AppTheme.Text),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(12),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var copy = ToolsUiFactory.ActionButton("Copiar trecho", AppTheme.Surface3);
        copy.FontWeight = FontWeights.Normal;
        copy.Padding = new Thickness(14, 6, 14, 6);
        copy.HorizontalAlignment = HorizontalAlignment.Left;
        copy.Margin = new Thickness(0, 12, 0, 0);
        copy.Click += (_, _) => { if (snippet.Text.Length > 0) Clipboard.SetText(snippet.Text); };

        var content = new DockPanel { Visibility = Visibility.Collapsed };
        DockPanel.SetDock(title, Dock.Top); content.Children.Add(title);
        DockPanel.SetDock(meta, Dock.Top); content.Children.Add(meta);
        DockPanel.SetDock(copy, Dock.Bottom); content.Children.Add(copy);
        content.Children.Add(snippet);

        var placeholder = new TextBlock
        {
            Text = "Selecione um resultado para ver o trecho completo.",
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.TextMuted),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };

        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is DependencyHit h)
            {
                title.Text = h.Name;
                meta.Text = string.IsNullOrEmpty(h.Entity) ? h.Kind : $"{h.Kind} · tabela {h.Entity}";
                snippet.Text = h.Snippet;
                content.Visibility = Visibility.Visible;
                placeholder.Visibility = Visibility.Collapsed;
            }
            else
            {
                content.Visibility = Visibility.Collapsed;
                placeholder.Visibility = Visibility.Visible;
            }
        };

        return new Border
        {
            Background = AppTheme.Brush(AppTheme.Surface),
            BorderBrush = AppTheme.Brush(AppTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(20),
            Margin = new Thickness(14, 0, 0, 0),
            Child = new Grid { Children = { placeholder, content } },
        };
    }

    // ── Exportar ──────────────────────────────────────────────────────────────

    private void Export()
    {
        if (vm.Results.Count == 0)
        {
            vm.StatusText = "Nada para exportar: faça uma busca primeiro.";
            return;
        }
        if (ToolsUiFactory.PickSaveFile($"dependencias_{SafeName(vm.SearchTerm)}_{DateTime.Now:yyyyMMdd_HHmm}.xlsx", "Excel (*.xlsx)|*.xlsx") is not { } path) return;
        try { vm.ExportTo(path); }
        catch (Exception ex) { vm.StatusText = $"✗ Erro ao exportar: {ex.Message}"; }
    }

    private static string SafeName(string s)
    {
        var name = string.Concat(s.Trim().Where(c => !System.IO.Path.GetInvalidFileNameChars().Contains(c)));
        return string.IsNullOrEmpty(name) ? "busca" : name;
    }

    // ── Peças visuais ─────────────────────────────────────────────────────────

    private static TextBlock Icon(string glyph, double size, Color color) => new()
    {
        Text = glyph,
        FontFamily = new FontFamily(Fluent),
        FontSize = size,
        Foreground = AppTheme.Brush(color),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static Button RoundButton(string glyph, string tip, Color bg) => new()
    {
        Content = Icon(glyph, 15, Colors.White),
        ToolTip = tip,
        Width = 40,
        Height = 40,
        Background = AppTheme.Brush(bg),
        Cursor = Cursors.Hand,
        Template = RoundTemplate,
    };

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static T Xaml<T>(string xaml) => (T)XamlReader.Parse(xaml);

    private const string Ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";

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

    /// <summary>Cartão de resultado: selo do tipo, nome, tabela e uma linha do trecho.</summary>
    private static readonly DataTemplate HitTemplate = Xaml<DataTemplate>($"""
        <DataTemplate {Ns}>
            <Grid Margin="16,12,16,12">
                <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
                <Border x:Name="Badge" CornerRadius="8" Padding="8,3,8,3" MinWidth="108" VerticalAlignment="Top" Margin="0,1,14,0" Background="{Hex(AppTheme.Surface3)}">
                    <TextBlock x:Name="BadgeText" Text="{"{"}Binding Kind{"}"}" HorizontalAlignment="Center" FontSize="11" FontWeight="SemiBold" Foreground="{Hex(AppTheme.TextSub)}"/>
                </Border>
                <StackPanel Grid.Column="1">
                    <DockPanel>
                        <TextBlock DockPanel.Dock="Right" Text="{"{"}Binding Entity{"}"}" FontSize="12" Foreground="{Hex(AppTheme.TextMuted)}" Margin="12,0,0,0"/>
                        <TextBlock Text="{"{"}Binding Name{"}"}" FontSize="13.5" FontWeight="SemiBold" Foreground="{Hex(AppTheme.Text)}" TextTrimming="CharacterEllipsis"/>
                    </DockPanel>
                    <TextBlock Text="{"{"}Binding Snippet{"}"}" FontFamily="Cascadia Mono, Consolas" FontSize="11.5" Foreground="{Hex(AppTheme.TextSub)}" TextTrimming="CharacterEllipsis" Margin="0,5,0,0"/>
                </StackPanel>
            </Grid>
            <DataTemplate.Triggers>
                {string.Concat(Kinds.Select(k => $"""
                <DataTrigger Binding="{"{"}Binding Kind{"}"}" Value="{k.Kind}">
                    <Setter TargetName="Badge" Property="Background" Value="#33{k.Color.R:X2}{k.Color.G:X2}{k.Color.B:X2}"/>
                    <Setter TargetName="BadgeText" Property="Foreground" Value="{Hex(k.Color)}"/>
                </DataTrigger>
                """))}
            </DataTemplate.Triggers>
        </DataTemplate>
        """);

    private static readonly Style HitContainer = Xaml<Style>($"""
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

    /// <summary>bool → Collapsed. whenTrue: some quando o valor é true.</summary>
    private sealed class BoolToCollapsed(bool whenTrue) : IValueConverter
    {
        public object Convert(object value, Type t, object p, System.Globalization.CultureInfo c) =>
            value is bool b && b == whenTrue ? Visibility.Collapsed : Visibility.Visible;
        public object ConvertBack(object value, Type t, object p, System.Globalization.CultureInfo c) => throw new NotSupportedException();
    }
}
