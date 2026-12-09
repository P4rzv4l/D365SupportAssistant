// =============================================================================
//  ToolsUiFactory.cs — Primitivos de UI reutilizáveis do ToolsView
// =============================================================================

using D365Assistant.Views.Tools.Theme;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace D365Assistant.Views.Tools.Components;

public static class ToolsUiFactory
{
    // ── Buttons ───────────────────────────────────────────────────────────────
    // Template plano: o padrão do WPF pinta botão desabilitado de cinza-claro,
    // que fica estourado no tema escuro. Aqui desabilitado = só mais apagado.
    private static readonly ControlTemplate FlatButtonTemplate = (ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
        <ControlTemplate TargetType="Button" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <Border x:Name="Bd" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Background="{TemplateBinding Background}" CornerRadius="6" Padding="{TemplateBinding Padding}">
                <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
            </Border>
            <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Bd" Property="Opacity" Value="0.85"/></Trigger>
                <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Bd" Property="Opacity" Value="0.4"/></Trigger>
            </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    // Cabeçalho de coluna escuro para ListView/GridView.
    public static readonly Style DarkColumnHeader = (Style)System.Windows.Markup.XamlReader.Parse("""
        <Style TargetType="GridViewColumnHeader" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <Setter Property="Background" Value="#161B22"/>
            <Setter Property="Foreground" Value="#8B949E"/>
            <Setter Property="FontWeight" Value="SemiBold"/>
            <Setter Property="HorizontalContentAlignment" Value="Left"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="GridViewColumnHeader">
                        <Border Background="{TemplateBinding Background}" BorderBrush="#30363D" BorderThickness="0,0,0,1" Padding="10,8,10,8">
                            <ContentPresenter HorizontalAlignment="Left"/>
                        </Border>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
        """);


    public static Button ActionButton(string text, Color bg) => new()
    {
        Content = text,
        Background = ToolsTheme.Brush(bg),
        Foreground = Brushes.White,
        BorderThickness = new Thickness(0),
        FontSize = 13,
        FontWeight = FontWeights.SemiBold,
        Cursor = Cursors.Hand,
        Padding = new Thickness(16, 9, 16, 9),
        Template = FlatButtonTemplate,
    };

    // ── Inputs ────────────────────────────────────────────────────────────────

    public static TextBox InputBox() => new()
    {
        Background = ToolsTheme.Brush(ToolsTheme.Bg),
        Foreground = ToolsTheme.Brush(ToolsTheme.Text),
        CaretBrush = ToolsTheme.Brush(ToolsTheme.Text),
        BorderBrush = ToolsTheme.Brush(ToolsTheme.Border),
        BorderThickness = new Thickness(1),
        FontSize = 13,
        FontFamily = new FontFamily("Consolas"),
        Padding = new Thickness(10, 7, 10, 7),
        VerticalContentAlignment = VerticalAlignment.Center,
    };

    public static TextBlock Label(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = ToolsTheme.Brush(ToolsTheme.TextSub),
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 10, 0),
    };

    // ── Card ──────────────────────────────────────────────────────────────────

    public static Border Card(Thickness? margin = null) => new()
    {
        Background = ToolsTheme.Brush(ToolsTheme.Surface),
        BorderBrush = ToolsTheme.Brush(ToolsTheme.Border),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(20, 16, 20, 16),
        Margin = margin ?? new Thickness(0),
    };

    // ── Divider ───────────────────────────────────────────────────────────────

    public static Border VerticalSeparator() => new()
    {
        Width = 1,
        Background = ToolsTheme.Brush(ToolsTheme.Surface2),
        Margin = new Thickness(0, 2, 18, 2),
    };

    // ── GridView column ───────────────────────────────────────────────────────

    public static GridViewColumn GridCol(string header, string binding, double width) => new()
    {
        Header = header,
        Width = width,
        DisplayMemberBinding = new Binding(binding),
    };

    // ── Binding factory ───────────────────────────────────────────────────────

    public static Binding Bind(
        string path,
        bool twoWay = false,
        IValueConverter? converter = null,
        string? stringFormat = null,
        UpdateSourceTrigger trigger = UpdateSourceTrigger.Default)
    {
        var b = new Binding(path)
        {
            Mode = twoWay ? BindingMode.TwoWay : BindingMode.OneWay,
            UpdateSourceTrigger = trigger,
        };
        if (converter != null) b.Converter = converter;
        if (stringFormat != null) b.StringFormat = stringFormat;
        return b;
    }

    // ── Blocos comuns das ferramentas ─────────────────────────────────────────

    /// <summary>Linha "rótulo | caixa de texto" ligada a uma propriedade; Enter dispara onEnter.</summary>
    public static Grid LabeledInput(string label, string binding, string tooltip, Action? onEnter = null)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(Label(label));
        var box = InputBox();
        box.ToolTip = tooltip;
        box.SetBinding(TextBox.TextProperty, Bind(binding, twoWay: true, trigger: UpdateSourceTrigger.PropertyChanged));
        if (onEnter is not null)
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) onEnter(); };
        Grid.SetColumn(box, 1);
        row.Children.Add(box);
        return row;
    }

    public static TextBlock StatusLine(string binding)
    {
        var status = new TextBlock
        {
            FontSize = 12,
            Foreground = ToolsTheme.Brush(ToolsTheme.TextSub),
            Margin = new Thickness(2, 0, 0, 10),
            TextWrapping = TextWrapping.Wrap,
        };
        status.SetBinding(TextBlock.TextProperty, Bind(binding));
        return status;
    }

    /// <summary>ListView escura com as colunas dadas, ligada à coleção itemsBinding.</summary>
    public static ListView DarkList(string itemsBinding, params GridViewColumn[] columns)
    {
        var grid = new GridView { ColumnHeaderContainerStyle = DarkColumnHeader };
        foreach (var c in columns) grid.Columns.Add(c);
        var list = new ListView
        {
            View = grid,
            Background = ToolsTheme.Brush(ToolsTheme.Surface),
            Foreground = ToolsTheme.Brush(ToolsTheme.Text),
            BorderBrush = ToolsTheme.Brush(ToolsTheme.Border),
            BorderThickness = new Thickness(1),
            FontSize = 12,
        };
        list.SetBinding(ItemsControl.ItemsSourceProperty, Bind(itemsBinding));
        return list;
    }

    /// <summary>Pergunta onde salvar o .xlsx e chama export(caminho). Devolve o erro, se houver.</summary>
    public static string? SaveExcel(string fileName, Action<string> export)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "Excel (*.xlsx)|*.xlsx", FileName = fileName };
        if (dlg.ShowDialog() != true) return null;
        try { export(dlg.FileName); return null; }
        catch (Exception ex) { return $"✗ Erro ao exportar: {ex.Message}"; }
    }
}
