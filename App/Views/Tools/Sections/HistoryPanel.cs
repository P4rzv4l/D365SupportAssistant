// =============================================================================
//  HistoryPanel.cs — Tela "Histórico e favoritos": registros, listas e
//  consultas FetchXML abertos recentemente, filtrados por ambiente, com
//  favoritos. Os mesmos itens aparecem na paleta Ctrl+K com a busca vazia.
// =============================================================================

using D365Assistant.Core.Services.Tools;
using D365Assistant.Views.Theme;
using Serilog;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections;

public static class HistoryPanel
{
    private const string AllEnvs = "Todos os ambientes";

    /// <summary>Abre um item: registro/tabela no navegador, consulta na tela FetchXML.</summary>
    public static void Open(UsageEntry e)
    {
        if (e.Kind == UsageEntry.Query)
        {
            FetchXmlPanel.Load?.Invoke(e.Env, e.Target);
            (Application.Current.MainWindow as MainWindow)?.Go("Tool:FetchXml");
        }
        else
            Process.Start(new ProcessStartInfo(e.Target) { UseShellExecute = true });
        UsageHistory.Add(e.Kind, e.Env, e.Title, e.Target);
    }

    public static UIElement Build()
    {
        var env = new ComboBox { Width = 320 };
        var onlyFav = Chip("Só favoritos");
        var search = Borderless(null, "Filtrar pelo título", 13);
        search.Width = 240;
        var list = CardList(CardTemplate(nameof(UsageEntry.Shown), badge: nameof(UsageEntry.Kind),
            right: nameof(UsageEntry.When), sub: nameof(UsageEntry.Env), badgeWidth: 70,
            badgeColors: [(UsageEntry.Record, AppTheme.Accent), (UsageEntry.Table, AppTheme.Green), (UsageEntry.Query, AppTheme.Yellow)]));
        list.SelectionMode = SelectionMode.Extended;
        var status = Status(text: "Registros e listas abertos pela paleta (Ctrl+K) e consultas executadas no FetchXML ficam aqui.");
        var body = WithEmpty(TablePanel(list), EmptyState("", "Nada ainda. Abra um registro pela paleta (Ctrl+K) ou execute um FetchXML."),
            () => list.Items.Count == 0);

        void Reload()
        {
            var all = UsageHistory.All();
            var keep = env.SelectedItem as string ?? AllEnvs;
            env.ItemsSource = new[] { AllEnvs }.Concat(all.Select(x => x.Env).Distinct(StringComparer.OrdinalIgnoreCase).Order()).ToList();
            env.SelectedItem = keep;
            if (env.SelectedIndex < 0) env.SelectedIndex = 0;
            var q = search.Text.Trim();
            list.ItemsSource = all
                .Where(x => env.SelectedIndex <= 0 || string.Equals(x.Env, (string)env.SelectedItem, StringComparison.OrdinalIgnoreCase))
                .Where(x => onlyFav.IsChecked != true || x.Favorite)
                .Where(x => q.Length == 0 || CommandPalette.Matches(x.Title, q))
                .OrderByDescending(x => x.Favorite).ThenByDescending(x => x.At)
                .ToList();
            Refresh(body);
        }

        var reloading = false;
        void SafeReload() { if (reloading) return; reloading = true; try { Reload(); } finally { reloading = false; } }
        env.SelectionChanged += (_, _) => SafeReload();
        onlyFav.Click += (_, _) => SafeReload();
        search.TextChanged += (_, _) => SafeReload();
        UsageHistory.Changed += () => list.Dispatcher.BeginInvoke(SafeReload);

        List<UsageEntry> Selected() => list.SelectedItems.Cast<UsageEntry>().ToList();
        void Each(Action<UsageEntry> act)
        {
            var sel = Selected();
            if (sel.Count == 0) { status.Text = "Selecione um ou mais itens."; return; }
            try { sel.ForEach(act); }
            catch (Exception ex) { Log.Warning(ex, "[Histórico] Falha"); status.Text = $"✗ {ex.Message}"; }
        }

        var open = Primary("Abrir");
        open.Click += (_, _) => Each(Open);
        list.MouseDoubleClick += (_, _) => Each(Open);
        var fav = Secondary("Favoritar", "");
        fav.ToolTip = "Marca ou desmarca como favorito";
        fav.Click += (_, _) => Each(e => UsageHistory.SetFavorite(e, !e.Favorite));
        var remove = Secondary("Remover", "");
        remove.Click += (_, _) => Each(UsageHistory.Remove);
        var clear = Secondary("Limpar recentes", "");
        clear.ToolTip = "Apaga o histórico e mantém os favoritos";
        clear.Click += (_, _) =>
        {
            if (MessageBox.Show("Apagar o histórico? Os favoritos ficam.", "Limpar recentes", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                UsageHistory.ClearRecent();
        };

        var filters = Row(12, env, search, onlyFav);
        var bar = CommandBar("", new StackPanel { Children = { Hint("Ambiente, busca e favoritos", 12), filters } });
        filters.Margin = new Thickness(0, 8, 0, 0);
        var root = Page(null, new DockPanel
        {
            Children = { WithDock(Header(status, open, fav, remove, clear), Dock.Top), body },
        }, bar);
        root.IsVisibleChanged += (_, e) => { if ((bool)e.NewValue) SafeReload(); };
        return root;
    }

    private static UIElement WithDock(UIElement e, Dock d) { DockPanel.SetDock(e, d); return e; }
}
