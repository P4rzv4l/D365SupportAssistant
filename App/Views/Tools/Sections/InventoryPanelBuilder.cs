// =============================================================================
//  InventoryPanelBuilder.cs — Tela "Inventário do ambiente".
//  Ambiente na barra de comando; apps, fluxos, conexões e maiores tabelas em
//  cartões, com filtro por tipo e por "com alerta".
// =============================================================================

using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Services.Tools;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using Serilog;
using System.Collections.ObjectModel;
using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections;

public sealed class InventoryPanelBuilder(EnvironmentInventoryService service, AppSettings cfg)
{
    private static readonly (string, System.Windows.Media.Color)[] KindColors =
    [
        ("App canvas", AppTheme.Blue), ("App model-driven", AppTheme.Blue), ("Fluxo", AppTheme.Purple),
        ("Conexão", AppTheme.Orange), ("Conexão (status)", AppTheme.Orange), ("Capacidade", AppTheme.Blue), ("Tabela", AppTheme.Green), ("Aviso", AppTheme.Red),
    ];

    public UIElement Build()
    {
        var rows = new ObservableCollection<InventoryRow>();
        Func<InventoryRow, bool> filter = _ => true;
        var view = CollectionViewSource.GetDefaultView(rows);
        view.Filter = o => filter((InventoryRow)o);

        var status = Status(text: "Lista apps, fluxos, connection references e as maiores tabelas, apontando o que pede atenção.");
        var url = Borderless(null, "URL do ambiente, ex.: https://org.crm2.dynamics.com", 16);
        url.Text = cfg.Dataverse.IsConfigured ? cfg.Dataverse.Url.TrimEnd('/') : "";
        var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };

        void Filters()
        {
            int N(Func<InventoryRow, bool> f) => rows.Count(f);
            (string Label, Func<InventoryRow, bool> F)[] opts =
            [
                ($"Todos  {rows.Count}", _ => true),
                ($"Com alerta  {N(r => r.Issue.Length > 0)}", r => r.Issue.Length > 0),
                ($"Apps  {N(r => r.Kind.StartsWith("App"))}", r => r.Kind.StartsWith("App")),
                ($"Fluxos  {N(r => r.Kind == "Fluxo")}", r => r.Kind == "Fluxo"),
                ($"Conexões  {N(r => r.Kind.StartsWith("Conexão"))}", r => r.Kind.StartsWith("Conexão")),
                ($"Capacidade  {N(r => r.Kind == "Capacidade")}", r => r.Kind == "Capacidade"),
                ($"Tabelas  {N(r => r.Kind == "Tabela")}", r => r.Kind == "Tabela"),
            ];
            filter = _ => true;
            view.Refresh();
            ChipGroup(opts.Select(o => o.Label).ToList(), 0, i => { filter = opts[i].F; view.Refresh(); }, filters);
        }

        var admin = Chip("API de admin");
        admin.ToolTip = "Inclui a capacidade em GB e o status das conexões (pede login do Power Platform; capacidade precisa de admin)";
        var load = RoundButton("", "Levantar inventário (Enter)");
        async Task Load()
        {
            if (!load.IsEnabled) return;
            load.IsEnabled = false;
            status.Text = "Levantando inventário...";
            try
            {
                var env = url.Text;
                var withAdmin = admin.IsChecked == true;
                var list = await Task.Run(() => service.LoadAsync(env, default, withAdmin));
                rows.Clear();
                // Alertas primeiro; tabelas mantêm a ordem por tamanho.
                foreach (var r in list.OrderBy(r => r.Issue.Length == 0)) rows.Add(r);
                Filters();
                status.Text = $"{list.Count(r => r.Kind != "Aviso")} item(ns), {list.Count(r => r.Issue.Length > 0)} com alerta.";
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[Inventory] Falha");
                status.Text = $"✗ {ex.Message}";
            }
            finally { load.IsEnabled = true; }
        }
        load.Click += async (_, _) => await Load();
        url.KeyDown += async (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) await Load(); };

        var export = Secondary("Exportar", "");
        export.Click += (_, _) =>
        {
            if (rows.Count == 0) { status.Text = "Nada para exportar: levante o inventário primeiro."; return; }
            if (ToolsUiFactory.PickSaveFile($"inventario_{DateTime.Now:yyyyMMdd_HHmm}.xlsx") is not { } path) return;
            try
            {
                var t = new DataTable("Inventário");
                t.Columns.Add("Tipo"); t.Columns.Add("Nome"); t.Columns.Add("Detalhe"); t.Columns.Add("Alerta");
                foreach (var r in rows) t.Rows.Add(r.Kind, r.Name, r.Detail, r.Issue);
                TabularFile.Save(t, path);
                status.Text = $"✓ Exportado: {path}";
            }
            catch (Exception ex) { Log.Warning(ex, "[Inventory] Exportar"); status.Text = $"✗ {ex.Message}"; }
        };

        var list = CardList(CardTemplate(nameof(InventoryRow.Name), nameof(InventoryRow.Kind), nameof(InventoryRow.Issue),
            nameof(InventoryRow.Detail), KindColors, badgeWidth: 64), view);
        var body = new DockPanel();
        var header = Header(status, admin, export);
        DockPanel.SetDock(header, Dock.Top); body.Children.Add(header);
        DockPanel.SetDock(filters, Dock.Top); body.Children.Add(filters);
        body.Children.Add(WithEmpty(list, EmptyState("", "Apps, fluxos, conexões e tabelas do ambiente aparecem aqui."), () => rows.Count == 0, rows));

        var note = Hint($"Conexões: aponta referências sem conexão; ligue “API de admin” para ver as conexões quebradas e a capacidade em GB. Tabelas: as {EnvironmentInventoryService.TopTables} maiores em registros (contagem do Dataverse, atualizada a cada ~24h).", 11);
        note.Margin = new Thickness(8, 12, 0, 0);
        note.TextWrapping = TextWrapping.Wrap;
        return Page(null, body, CommandBar("", url, load), note);
    }
}
