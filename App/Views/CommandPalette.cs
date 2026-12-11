// =============================================================================
//  CommandPalette.cs — Paleta de comandos (Ctrl+K): ferramentas da sidebar,
//  tabelas do ambiente (abre a lista no navegador) e registro por GUID
//  ("account 0000...-..." abre o registro). Colar uma URL troca o ambiente.
//  As ferramentas vêm da própria sidebar: entrada nova aparece aqui sozinha.
//  Com a busca vazia mostra os favoritos e recentes do ambiente; Ctrl+D favorita.
// =============================================================================

using D365Assistant.Core.Services.Settings;
using D365Assistant.Core.Services.Tools;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Sections;
using Serilog;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views;

/// <summary>Uma linha da paleta. KeepOpen: a paleta continua aberta depois de executar.</summary>
public sealed record PaletteItem(string Glyph, string Title, string Sub, Action? Run, bool KeepOpen = false, UsageEntry? Entry = null);

public sealed partial class CommandPalette : Window
{
    private static readonly string EnvFile = Path.Combine(AppPaths.DataDir, "paleta_ambiente.txt");
    private static readonly Dictionary<string, List<TableInfo>> TablesByEnv = new(StringComparer.OrdinalIgnoreCase);

    private readonly IReadOnlyList<PaletteItem> _tools;
    private readonly BulkUpdateService _tables;
    private readonly TextBox _input;
    private readonly ListBox _list;
    private readonly TextBlock _status;
    private string _env;
    private bool _closing;

    [GeneratedRegex(@"[0-9a-fA-F]{8}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{12}")]
    private static partial Regex GuidRx();

    public CommandPalette(Window owner, IReadOnlyList<PaletteItem> tools, BulkUpdateService tables, string defaultEnv)
    {
        Owner = owner;
        _tools = tools;
        _tables = tables;
        _env = File.Exists(EnvFile) ? File.ReadAllText(EnvFile).Trim() : defaultEnv.TrimEnd('/');

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Width = 640;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = owner.Left + (owner.ActualWidth - Width) / 2;
        Top = owner.Top + 90;

        _input = Borderless(null, "Ferramenta, tabela, \"tabela GUID\" ou URL do ambiente", 16);
        _input.TextChanged += (_, _) => Filter();
        _input.PreviewKeyDown += OnKey;
        _list = new ListBox
        {
            ItemTemplate = Xaml<DataTemplate>($"""
                <DataTemplate {Ns}>
                    <DockPanel Margin="12,8,12,8">
                        <TextBlock Text="{"{Binding Glyph}"}" FontFamily="{IconFont}" FontSize="14" Width="26" VerticalAlignment="Center" Foreground="{Hex(AppTheme.TextSub)}"/>
                        <TextBlock DockPanel.Dock="Right" Text="{"{Binding Sub}"}" FontSize="11.5" Foreground="{Hex(AppTheme.TextMuted)}" Margin="12,0,0,0" VerticalAlignment="Center"/>
                        <TextBlock Text="{"{Binding Title}"}" FontSize="13.5" Foreground="{Hex(AppTheme.Text)}" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/>
                    </DockPanel>
                </DataTemplate>
                """),
            ItemContainerStyle = Xaml<Style>($"""
                <Style TargetType="ListBoxItem" {Ns}>
                    <Setter Property="Cursor" Value="Hand"/>
                    <Setter Property="Template"><Setter.Value>
                        <ControlTemplate TargetType="ListBoxItem">
                            <Border x:Name="Bd" Background="Transparent" CornerRadius="10"><ContentPresenter/></Border>
                            <ControlTemplate.Triggers>
                                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Bd" Property="Background" Value="{Hex(AppTheme.RowHover)}"/></Trigger>
                                <Trigger Property="IsSelected" Value="True"><Setter TargetName="Bd" Property="Background" Value="{Hex(AppTheme.RowSelected)}"/></Trigger>
                            </ControlTemplate.Triggers>
                        </ControlTemplate>
                    </Setter.Value></Setter>
                </Style>
                """),
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MaxHeight = 380,
            Margin = new Thickness(0, 10, 0, 6),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is FrameworkElement { DataContext: PaletteItem }) RunSelected();
        };
        _status = Hint("", 11.5);
        _status.Margin = new Thickness(4, 0, 0, 0);

        var search = new DockPanel();
        var icon = Icon("", 16, AppTheme.TextSub);
        icon.Margin = new Thickness(2, 0, 12, 0);
        search.Children.Add(icon);
        search.Children.Add(_input);
        Content = new Border
        {
            Background = AppTheme.Brush(AppTheme.Surface),
            BorderBrush = AppTheme.Brush(AppTheme.Border2),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(16, 14, 16, 12),
            Margin = new Thickness(12), // espaço para a sombra
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.45 },
            Child = new StackPanel { Children = { search, _list, _status } },
        };

        Deactivated += (_, _) => SafeClose();
        Loaded += (_, _) => { _input.Focus(); Filter(); _ = LoadTablesAsync(); };
    }

    private void SafeClose()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: SafeClose(); e.Handled = true; break;
            case Key.Enter when EasterEgg.Grimoire.IsSpell(_input.Text): SafeClose(); EasterEgg.Grimoire.Reveal(spell: true); e.Handled = true; break;
            case Key.Enter: RunSelected(); e.Handled = true; break;
            case Key.Down: Move(1); e.Handled = true; break;
            case Key.Up: Move(-1); e.Handled = true; break;
            case Key.D when Keyboard.Modifiers == ModifierKeys.Control: ToggleFavorite(); e.Handled = true; break;
        }
    }

    private void Move(int delta)
    {
        if (_list.Items.Count == 0) return;
        _list.SelectedIndex = Math.Clamp(_list.SelectedIndex + delta, 0, _list.Items.Count - 1);
        _list.ScrollIntoView(_list.SelectedItem);
    }

    private void RunSelected()
    {
        if (_list.SelectedItem is not PaletteItem { Run: { } run } item) return;
        try { run(); }
        catch (Exception ex) { Log.Warning(ex, "[Paleta] Falha"); _status.Text = $"✗ {ex.Message}"; return; }
        if (!item.KeepOpen) SafeClose();
    }

    private void ToggleFavorite()
    {
        if (_list.SelectedItem is not PaletteItem { Entry: { } entry }) { _status.Text = "Só registros, listas e consultas viram favoritos."; return; }
        var index = _list.SelectedIndex;
        var fav = !UsageHistory.All().Any(x => x.Same(entry) && x.Favorite);
        UsageHistory.SetFavorite(entry, fav);
        Filter();
        _list.SelectedIndex = Math.Min(index, _list.Items.Count - 1);
        _status.Text = fav ? "★ Favoritado." : "Removido dos favoritos.";
    }

    private static string Glyph(string kind) => kind switch { UsageEntry.Query => "\uE943", UsageEntry.Table => "\uE8A5", _ => "\uE8A7" };

    private static PaletteItem HistoryItem(UsageEntry e) =>
        new(Glyph(e.Kind), e.Shown, (e.Favorite ? "Favorito" : "Recente") + " · " + e.Kind, () => HistoryPanel.Open(e), Entry: e);

    /// <summary>Item que abre a URL e entra no histórico (e pode ser favoritado com Ctrl+D).</summary>
    private static PaletteItem Opener(string kind, string env, string title, string url)
    {
        var e = new UsageEntry(kind, env, title, url, DateTime.Now);
        return new(Glyph(kind), "Abrir " + title, kind, () => HistoryPanel.Open(e), Entry: e);
    }

    // ── Ambiente e tabelas ───────────────────────────────────────────────────

    private List<TableInfo>? Tables => TablesByEnv.GetValueOrDefault(_env);

    private async Task LoadTablesAsync()
    {
        if (_env.Length == 0) { UpdateStatus(); return; }
        if (Tables is not null) { UpdateStatus(); return; }
        var env = _env;
        _status.Text = $"Ambiente: {env} · carregando tabelas...";
        try
        {
            TablesByEnv[env] = await Task.Run(() => _tables.ListTablesAsync(env, null));
            if (env == _env) { UpdateStatus(); Filter(); }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[Paleta] Tabelas de {Env}", env);
            if (env == _env) _status.Text = $"Ambiente: {env} · ✗ tabelas: {ex.Message}";
        }
    }

    private void UpdateStatus() => _status.Text = _env.Length == 0
        ? "Sem ambiente: cole a URL (https://org.crm2.dynamics.com) para buscar tabelas e abrir registros."
        : $"Ambiente: {_env}" + (Tables is { } t ? $" · {t.Count} tabelas" : "") + "   ↑↓ Enter Esc · Ctrl+D favorita";

    private void UseEnvironment(string url)
    {
        _env = url;
        Directory.CreateDirectory(AppPaths.DataDir);
        File.WriteAllText(EnvFile, url);
        _input.Clear();
        _ = LoadTablesAsync();
    }

    // ── Filtro ───────────────────────────────────────────────────────────────

    private void Filter()
    {
        var q = _input.Text.Trim();
        var items = new List<PaletteItem>();

        if (Uri.TryCreate(q, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            var env = uri.GetLeftPart(UriPartial.Authority);
            items.Add(new("", $"Usar o ambiente {env}", "Enter", () => UseEnvironment(env), KeepOpen: true));
        }
        else if (GuidRx().Match(q) is { Success: true } m)
        {
            var id = Guid.Parse(m.Value);
            var hint = (q[..m.Index] + " " + q[(m.Index + m.Length)..]).Trim();
            items.AddRange(RecordItems(id, hint));
        }
        else
        {
            var history = UsageHistory.All();
            if (q.Length == 0) // favoritos e recentes deste ambiente primeiro
                items.AddRange(history
                    .Where(h => _env.Length == 0 || string.Equals(h.Env, _env, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(h => h.Favorite).ThenByDescending(h => h.At)
                    .Take(10).Select(HistoryItem));
            items.AddRange(_tools.Where(t => Matches(t.Title + " " + t.Sub, q)));
            if (q.Length >= 2)
                items.AddRange(history.Where(h => Matches(h.Title + " " + h.Kind, q)).Take(10).Select(HistoryItem));
            if (q.Length >= 2 && Tables is { } tables && _env.Length > 0)
                items.AddRange(tables.Where(t => Matches(t.Display, q)).Take(30)
                    .Select(t => Opener(UsageEntry.Table, _env, $"lista: {t.Display}", $"{_env}/main.aspx?etn={t.LogicalName}&pagetype=entitylist")));
        }

        _list.ItemsSource = items;
        _list.SelectedIndex = items.Count > 0 ? 0 : -1;
        if (items.Count == 0 && q.Length > 0)
            _list.ItemsSource = new[] { new PaletteItem("", "Nada encontrado", "", null) };
    }

    private IEnumerable<PaletteItem> RecordItems(Guid id, string tableHint)
    {
        if (_env.Length == 0)
            return [new("", "Cole a URL do ambiente primeiro (https://org.crm2.dynamics.com)", "", null)];

        PaletteItem Item(string logical, string display) =>
            Opener(UsageEntry.Record, _env, $"registro {id} em {display}", $"{_env}/main.aspx?etn={logical}&id={id}&pagetype=entityrecord");

        if (tableHint.Length == 0)
            return [new("", "Diga a tabela antes do GUID, ex.: account " + id, "", null)];
        if (Tables is not { } tables)
            return [Item(tableHint.ToLowerInvariant(), tableHint.ToLowerInvariant())];

        var exact = tables.FirstOrDefault(t => t.LogicalName.Equals(tableHint, StringComparison.OrdinalIgnoreCase));
        return exact is not null
            ? [Item(exact.LogicalName, exact.Display)]
            : tables.Where(t => Matches(t.Display, tableHint)).Take(10).Select(t => Item(t.LogicalName, t.Display));
    }

    /// <summary>Todas as palavras da busca aparecem no texto (sem caixa e sem acento).</summary>
    internal static bool Matches(string text, string query)
    {
        var t = Fold(text);
        return Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries).All(t.Contains);
    }

    private static string Fold(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString();
    }
}
