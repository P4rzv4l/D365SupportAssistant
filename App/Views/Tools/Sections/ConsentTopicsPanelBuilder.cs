// =============================================================================
//  ConsentTopicsPanelBuilder.cs — Ferramenta "Tópicos de consentimento"
// =============================================================================

using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Services.Tools;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using Serilog;
using System.Data;
using System.Windows;
using System.Windows.Controls;

namespace D365Assistant.Views.Tools.Sections;

public sealed class ConsentTopicsPanelBuilder(ConsentTopicService service, AppSettings cfg)
{
    public UIElement Build()
    {
        var dock = new DockPanel();
        var status = new TextBlock { FontSize = 12, Foreground = AppTheme.Brush(AppTheme.TextSub), Margin = new Thickness(2, 0, 0, 10),
                                     Text = "Lista os tópicos ativos do Customer Insights - Journeys com a finalidade de cada um." };
        var grid = ToolsUiFactory.DataGrid();
        var url = ToolsUiFactory.InputBox();
        url.Text = cfg.Dataverse.IsConfigured ? cfg.Dataverse.Url.TrimEnd('/') : "";
        url.ToolTip = "Ex: https://org.crm2.dynamics.com";
        DataTable? result = null;

        var load = ToolsUiFactory.ActionButton("Listar tópicos", AppTheme.Primary);
        load.Click += async (_, _) =>
        {
            load.IsEnabled = false;
            status.Text = "Buscando tópicos...";
            try
            {
                var env = url.Text;
                var topics = await Task.Run(() => service.ListActiveAsync(env));
                result = new DataTable("Tópicos");
                result.Columns.Add("Nome");
                result.Columns.Add("Finalidade");
                result.Columns.Add("Id");
                foreach (var t in topics) result.Rows.Add(t.Name, t.Purpose, t.Id);
                grid.ItemsSource = result.DefaultView;
                status.Text = $"{topics.Count} tópico(s) ativo(s).";
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[ConsentTopics] Falha");
                status.Text = $"✗ {ex.Message}";
            }
            finally { load.IsEnabled = true; }
        };

        var export = ToolsUiFactory.ActionButton("⬇  Exportar", AppTheme.Surface3);
        export.Margin = new Thickness(8, 0, 0, 0);
        export.Click += (_, _) =>
        {
            if (result is null) { status.Text = "Nada para exportar: liste os tópicos primeiro."; return; }
            if (ToolsUiFactory.PickSaveFile($"topicos_{DateTime.Now:yyyyMMdd_HHmm}.xlsx") is { } path)
                status.Text = Try(() => TabularFile.Save(result, path), $"✓ Exportado: {path}");
        };

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(ToolsUiFactory.Label("URL do ambiente *"));
        Grid.SetColumn(url, 1); row.Children.Add(url);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0), Children = { load, export } };
        Grid.SetColumn(buttons, 2); row.Children.Add(buttons);

        var card = ToolsUiFactory.Card(new Thickness(0, 0, 0, 12));
        card.Child = new StackPanel { Children = { ToolsUiFactory.CardTitle("Tópicos de consentimento ativos"), row } };
        DockPanel.SetDock(card, Dock.Top); dock.Children.Add(card);
        DockPanel.SetDock(status, Dock.Top); dock.Children.Add(status);
        dock.Children.Add(grid);
        return dock;
    }

    internal static string Try(Action a, string ok)
    {
        try { a(); return ok; }
        catch (Exception ex) { Log.Warning(ex, "[Ferramentas] Falha"); return $"✗ {ex.Message}"; }
    }
}
