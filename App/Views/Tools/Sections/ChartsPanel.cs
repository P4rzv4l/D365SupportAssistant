// =============================================================================
//  ChartsPanel.cs — Tela "Gráficos rápidos": roda um FetchXML, agrupa por uma
//  coluna (contagem, soma ou média) e desenha barras. "Fixar" guarda o gráfico
//  no dashboard local, que se atualiza com um clique.
// =============================================================================

using D365Assistant.Core.Services.Tools;
using D365Assistant.Views.Theme;
using Serilog;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections;

public static class ChartsPanel
{
    private static readonly string[] Measures = ["Contagem", "Soma", "Média"];
    private static readonly string[] Orders = ["Maior valor primeiro", "Ordem da consulta"];

    private const string Sample = """
        <fetch top="5000">
          <entity name="incident">
            <attribute name="ownerid" />
            <attribute name="prioritycode" />
            <filter>
              <condition attribute="statecode" operator="eq" value="0" />
            </filter>
          </entity>
        </fetch>
        """;

    public static UIElement Build(DataExplorerService svc, string defaultUrl)
    {
        var url = Borderless(null, "URL do ambiente (ex.: https://org.crm2.dynamics.com)");
        url.Text = defaultUrl;
        var run = Primary("Executar");
        var editor = FetchXmlPanel.Mono(150);
        editor.Text = Sample;
        editor.Margin = new Thickness(0, 12, 0, 0);

        var group = new ComboBox { Width = 200 };
        var measure = new ComboBox { Width = 120, ItemsSource = Measures, SelectedIndex = 0 };
        var value = new ComboBox { Width = 200, IsEnabled = false };
        var order = new ComboBox { Width = 180, ItemsSource = Orders, SelectedIndex = 0 };
        var pin = Secondary("Fixar no dashboard", "");
        pin.VerticalAlignment = VerticalAlignment.Bottom;
        pin.Margin = new Thickness(0, 0, 0, 14);
        var options = new WrapPanel { Margin = new Thickness(6, 14, 0, 0) };
        foreach (var (label, c) in new (string, UIElement)[] { ("Agrupar por", group), ("Medida", measure), ("Coluna de valor", value), ("Ordem", order) })
        {
            var f = Field(label, c, 0);
            f.Margin = new Thickness(0, 0, 16, 14);
            options.Children.Add(f);
        }
        options.Children.Add(pin);

        var status = Status(text: "Escreva o FetchXML (pode ser aggregate com groupby), clique em Executar e escolha a coluna do eixo.");
        var preview = Panel(EmptyState("", "O gráfico aparece aqui."));
        var cards = new WrapPanel();
        var refreshAll = Secondary("Atualizar tudo", "");
        var dashHead = Header(Title("Dashboard", 14), refreshAll);
        dashHead.Margin = new Thickness(2, 22, 0, 10);
        var dashEmpty = Hint("Nada fixado ainda. Monte um gráfico e clique em Fixar no dashboard.", 12);
        dashEmpty.Margin = new Thickness(4, 0, 0, 0);

        IReadOnlyList<JsonElement> records = [];
        var charts = QuickCharts.LoadDashboard();

        ChartSpec? Spec()
        {
            if (group.SelectedItem is not string g) return null;
            var m = (ChartMeasure)measure.SelectedIndex;
            var v = m == ChartMeasure.Count ? null : value.SelectedItem as string;
            return new ChartSpec(FetchXmlPanel.QueryTitle(editor.Text) + " · " + Describe(m, g, v), url.Text.Trim(), editor.Text, g, v, m, order.SelectedIndex == 0);
        }

        void Redraw()
        {
            value.IsEnabled = measure.SelectedIndex > 0;
            if (Spec() is not { } s) return;
            if (s.Measure != ChartMeasure.Count && s.Value is null) { status.Text = "Escolha a coluna de valor para somar ou tirar a média."; return; }
            var pts = QuickCharts.Aggregate(records, s.Group, s.Value, s.Measure, s.ByValue);
            preview.Child = new StackPanel { Children = { Hint(Describe(s.Measure, s.Group, s.Value), 12), BarChart(pts) } };
            status.Text = $"{records.Count} registro(s) · {pts.Count} barra(s)";
        }
        group.SelectionChanged += (_, _) => Redraw();
        measure.SelectionChanged += (_, _) => Redraw();
        value.SelectionChanged += (_, _) => Redraw();
        order.SelectionChanged += (_, _) => Redraw();

        async Task<FetchRun?> Fetch(string env, string xml, TextBlock where)
        {
            try { return await svc.RunFetchAsync(env, xml, formatted: true); }
            catch (Exception ex) { Log.Warning(ex, "[Gráficos] Falha"); where.Text = $"✗ {ex.Message}"; return null; }
        }

        run.Click += async (_, _) =>
        {
            run.IsEnabled = false;
            status.Text = "Executando...";
            try
            {
                if (await Fetch(url.Text.Trim(), editor.Text, status) is not { } r) return;
                records = r.Records ?? [];
                var cols = r.Table.Columns.Cast<System.Data.DataColumn>().Select(c => c.ColumnName).ToList();
                var (g, v) = (group.SelectedItem as string, value.SelectedItem as string);
                group.ItemsSource = cols;
                value.ItemsSource = cols;
                group.SelectedItem = g is not null && cols.Contains(g) ? g : cols.FirstOrDefault(c => !c.EndsWith("id")) ?? cols.FirstOrDefault();
                value.SelectedItem = v is not null && cols.Contains(v) ? v : null;
                Redraw();
                if (r.More) status.Text += " · há mais registros (use top ou um filtro)";
            }
            finally { run.IsEnabled = true; }
        };

        // ── Dashboard ────────────────────────────────────────────────────────

        void Save() { QuickCharts.SaveDashboard(charts); dashEmpty.Visibility = charts.Count == 0 ? Visibility.Visible : Visibility.Collapsed; }

        async Task RefreshCard(ChartSpec s, Border body, TextBlock sub)
        {
            sub.Text = "Atualizando...";
            if (await Fetch(s.Env, s.FetchXml, sub) is not { } r) return;
            body.Child = BarChart(QuickCharts.Aggregate(r.Records ?? [], s.Group, s.Value, s.Measure, s.ByValue));
            sub.Text = $"{s.Env} · {DateTime.Now:HH:mm}";
        }

        var cardRefreshers = new List<Func<Task>>();
        void AddCard(ChartSpec s)
        {
            var body = new Border { Margin = new Thickness(0, 12, 0, 0), Child = Hint("Clique em atualizar.", 12) };
            var sub = Hint(s.Env, 11.5);
            var reload = AppTheme.Button("Atualizar", AppTheme.Btn.Ghost, small: true);
            var edit = AppTheme.Button("Editar", AppTheme.Btn.Ghost, small: true);
            var remove = AppTheme.Button("Remover", AppTheme.Btn.Ghost, small: true);
            var title = new TextBlock { Text = s.Title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = AppTheme.Brush(AppTheme.Text), TextTrimming = TextTrimming.CharacterEllipsis };
            var head = Header(new StackPanel { Children = { title, sub } }, reload, edit, remove);
            var card = Panel(new StackPanel { Children = { head, body } });
            card.Width = 480;
            card.Margin = new Thickness(0, 0, 14, 14);
            Func<Task> refresh = () => RefreshCard(s, body, sub);
            cardRefreshers.Add(refresh);
            reload.Click += async (_, _) => await refresh();
            edit.Click += (_, _) =>
            {
                (url.Text, editor.Text) = (s.Env, s.FetchXml);
                measure.SelectedIndex = (int)s.Measure;
                order.SelectedIndex = s.ByValue ? 0 : 1;
                status.Text = "Consulta do gráfico carregada. Clique em Executar.";
            };
            remove.Click += (_, _) =>
            {
                charts.Remove(s);
                cardRefreshers.Remove(refresh);
                cards.Children.Remove(card);
                Save();
            };
            cards.Children.Add(card);
        }

        pin.Click += (_, _) =>
        {
            if (records.Count == 0 || Spec() is not { } s) { status.Text = "Execute a consulta e monte o gráfico antes de fixar."; return; }
            charts.Add(s);
            Save();
            AddCard(s);
            _ = cardRefreshers[^1]();
            status.Text = "✓ Fixado no dashboard.";
        };
        refreshAll.Click += async (_, _) => await Task.WhenAll(cardRefreshers.ToList().Select(f => f()));

        charts.ForEach(AddCard);
        Save();

        var top = new StackPanel { Children = { CommandBar("", new StackPanel { Children = { url, editor } }, run), options } };
        var root = Page(null, new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new StackPanel { Children = { Header(status), preview, dashHead, dashEmpty, cards } },
        }, top);
        var loaded = false;
        root.IsVisibleChanged += async (_, e) =>
        {
            if (!(bool)e.NewValue || loaded || cardRefreshers.Count == 0) return;
            loaded = true;
            await Task.WhenAll(cardRefreshers.ToList().Select(f => f()));
        };
        return root;
    }

    private static string Describe(ChartMeasure m, string group, string? value) => m switch
    {
        ChartMeasure.Sum => $"Soma de {value} por {group}",
        ChartMeasure.Average => $"Média de {value} por {group}",
        _ => $"Registros por {group}",
    };

    /// <summary>Barras horizontais: rótulo, barra (ponta arredondada) e valor; dica com o valor exato.</summary>
    internal static UIElement BarChart(IReadOnlyList<ChartPoint> points)
    {
        if (points.Count == 0) return Hint("Sem dados para o gráfico.", 12);
        var max = Math.Max(points.Max(p => p.Value), double.Epsilon);
        var fmt = points.All(p => p.Value == Math.Floor(p.Value)) ? "N0" : "N2";
        var grid = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MaxWidth = 200 });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < points.Count; i++)
        {
            var p = points[i];
            var shown = p.Value.ToString(fmt, CultureInfo.CurrentCulture);
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock
            {
                Text = p.Label, FontSize = 12, Foreground = AppTheme.Brush(AppTheme.TextSub), TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
            };
            Grid.SetRow(label, i);
            grid.Children.Add(label);

            var w = Math.Max(0, p.Value) / max;
            var track = new Grid { Background = System.Windows.Media.Brushes.Transparent, ToolTip = $"{p.Label}: {shown}" };
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - w + 0.0001, GridUnitType.Star) });
            var bar = new Border { Height = 18, Margin = new Thickness(0, 1, 0, 1), CornerRadius = new CornerRadius(0, 4, 4, 0), Background = AppTheme.Brush(AppTheme.Accent) };
            var num = new TextBlock { Text = shown, FontSize = 11.5, Foreground = AppTheme.Brush(AppTheme.Text), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
            Grid.SetColumn(num, 1);
            track.Children.Add(bar);
            track.Children.Add(num);
            Grid.SetRow(track, i);
            Grid.SetColumn(track, 1);
            grid.Children.Add(track);
        }
        return grid;
    }
}
