// =============================================================================
//  SolutionCheckerPanel.cs — Tela "Saúde da solução": roda o Solution checker
//  numa solução do ambiente e mostra os problemas por severidade, com o
//  detalhe e o link da regra ao lado. Exporta para Excel/CSV.
// =============================================================================

using D365Assistant.Core.Services.Tools;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using System.Collections.ObjectModel;
using System.Data;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections;

public static class SolutionCheckerPanel
{
    private static readonly string[] Severities = ["Critical", "High", "Medium", "Low", "Informational"];

    public static UIElement Build(AlmUi alm, SolutionCheckerService checker)
    {
        var solutions = new List<AlmSolution>();
        var issues = new ObservableCollection<CheckerIssue>();
        var status = Status(text: "Liste as soluções, escolha uma e clique em Analisar. A análise leva de 1 a 5 minutos.");
        var summary = Hint("", 12.5);
        string url = "";
        DockPanel root = null!;

        var combo = DH.Combo([]);
        combo.IsEditable = false;
        combo.Width = 380;
        var geo = DH.Combo(SolutionCheckerService.Geographies, "unitedstates");
        geo.IsEditable = false;
        geo.Width = 200;
        geo.ToolTip = "Região do checker. Sai da URL do ambiente (crm2 = southamerica); troque se der erro.";
        TextBox envBox = null!;
        var go = RoundButton("", "Listar soluções (Enter)");
        async Task List() => await AlmUi.RunAsync(root, status, "Listando soluções...", async _ =>
        {
            url = envBox.Text.Trim();
            geo.SelectedItem = SolutionCheckerService.GeographyFor(url);
            var list = (await Task.Run(() => alm.Svc.ListSolutionsAsync(url))).Where(s => !s.IsManaged).ToList();
            solutions.Clear(); solutions.AddRange(list);
            combo.ItemsSource = list.Select(s => $"{s.FriendlyName}  ({s.Version})").ToList();
            return $"{list.Count} solução(ões) não gerenciada(s). Escolha uma e clique em Analisar.";
        });
        var envField = alm.EnvField("URL do ambiente, ex.: DEV", out envBox, onEnter: () => _ = List());
        go.Click += async (_, _) => await List();

        var analyze = Primary("Analisar");
        analyze.VerticalAlignment = VerticalAlignment.Bottom;
        analyze.Margin = new Thickness(0, 0, 0, 14);
        analyze.Click += async (_, _) =>
        {
            if (combo.SelectedIndex < 0 || combo.SelectedIndex >= solutions.Count) { status.Text = "Liste e escolha uma solução primeiro."; return; }
            var s = solutions[combo.SelectedIndex];
            var g = geo.SelectedItem as string ?? "unitedstates";
            await AlmUi.RunAsync(root, status, $"Exportando {s.UniqueName}...", async p =>
            {
                var r = await Task.Run(() => checker.RunAsync(url, s.UniqueName, g, p));
                issues.Clear();
                foreach (var i in r.Issues.OrderBy(i => Array.IndexOf(Severities, i.Severity) is var x && x < 0 ? 9 : x)) issues.Add(i);
                summary.Text = r.Summary.ToString();
                return r.Status == "FinishedWithErrors"
                    ? $"⚠ {s.FriendlyName}: análise terminou, mas algumas regras não rodaram (relatório pode estar incompleto)."
                    : $"✓ {s.FriendlyName} analisada às {DateTime.Now:HH:mm}: {r.Issues.Count} problema(s).";
            });
        };

        var options = new WrapPanel { Margin = new Thickness(6, 14, 0, 0) };
        foreach (var (label, c) in new (string, UIElement)[] { ("Solução", combo), ("Região do checker", geo) })
        {
            var f = Field(label, c, 0);
            f.Margin = new Thickness(0, 0, 16, 14);
            options.Children.Add(f);
        }
        options.Children.Add(analyze);

        // ── Lista e detalhe ──
        var search = Borderless(null, "Filtrar por regra, componente ou mensagem", 13);
        var view = CollectionViewSource.GetDefaultView(issues);
        view.Filter = o => search.Text.Length == 0 || o is CheckerIssue i
            && (i.Rule + " " + i.Component + " " + i.Message).Contains(search.Text, StringComparison.OrdinalIgnoreCase);
        search.TextChanged += (_, _) => view.Refresh();
        var searchBar = Panel(search, 10);
        searchBar.Margin = new Thickness(0, 0, 0, 10);

        var list = CardList(CardTemplate(nameof(CheckerIssue.Rule), nameof(CheckerIssue.Severity), nameof(CheckerIssue.Location), nameof(CheckerIssue.Component),
            badgeColors: [("Critical", AppTheme.Red), ("High", AppTheme.Orange), ("Medium", AppTheme.Yellow), ("Low", AppTheme.Blue), ("Informational", AppTheme.Gray)],
            badgeWidth: 92), view);
        var detail = new DetailPane("Escolha um problema para ver a mensagem completa.");
        var help = Secondary("Abrir a regra", "");
        help.HorizontalAlignment = HorizontalAlignment.Left;
        help.Margin = new Thickness(0, 10, 0, 0);
        help.Click += (_, _) =>
        {
            if (list.SelectedItem is CheckerIssue { HelpUrl.Length: > 0 } i)
                Process.Start(new ProcessStartInfo(i.HelpUrl) { UseShellExecute = true });
        };
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not CheckerIssue i) { detail.Clear(); return; }
            detail.Show(i.Rule, $"{i.Severity} · {i.Component} {i.Location}".Trim(), i.Message);
            help.IsEnabled = i.HelpUrl.Length > 0;
        };

        var export = Secondary("Exportar", "");
        export.Click += (_, _) =>
        {
            if (issues.Count == 0) { status.Text = "Nada para exportar: rode a análise primeiro."; return; }
            if (ToolsUiFactory.PickSaveFile($"solution_checker_{DateTime.Now:yyyyMMdd_HHmm}.xlsx") is not { } path) return;
            var t = new DataTable("checker");
            foreach (var c in new[] { "Severidade", "Regra", "Componente", "Local", "Mensagem", "Ajuda" }) t.Columns.Add(c);
            foreach (var i in issues) t.Rows.Add(i.Severity, i.Rule, i.Component, i.Location, i.Message, i.HelpUrl);
            TabularFile.Save(t, path);
            status.Text = $"✓ Exportado: {path}";
        };

        var side = new DockPanel { Children = { WithDock(help, Dock.Bottom), detail.Root } };
        var main = AlmUi.Titled(new StackPanel { Children = { Header(status, export), summary } },
            WithEmpty(TablePanel(list), EmptyState("", "Os problemas encontrados aparecem aqui, dos críticos aos informativos."), () => issues.Count == 0, issues),
            searchBar);
        summary.Margin = new Thickness(2, 0, 0, 10);
        root = Page(null, Split(main, side, 320, 0.6), CommandBar("", envField, go), options);
        return root;
    }

    private static UIElement WithDock(UIElement e, Dock d) { DockPanel.SetDock(e, d); return e; }
}
