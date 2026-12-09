// =============================================================================
//  ConsentTopicsPanelBuilder.cs — Tela "Tópicos de consentimento".
//  Ambiente na barra de comando, tópicos ativos em cartões com a finalidade.
// =============================================================================

using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Services.Tools;
using D365Assistant.Views.Tools.Components;
using Serilog;
using System.Collections.ObjectModel;
using System.Data;
using System.Windows;
using System.Windows.Controls;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections;

public sealed class ConsentTopicsPanelBuilder(ConsentTopicService service, AppSettings cfg)
{
    public UIElement Build()
    {
        var topics = new ObservableCollection<ConsentTopic>();
        var status = Status(text: "Lista os tópicos ativos do Customer Insights - Journeys com a finalidade de cada um.");
        var url = Borderless(null, "URL do ambiente, ex.: https://org.crm2.dynamics.com", 16);
        url.Text = cfg.Dataverse.IsConfigured ? cfg.Dataverse.Url.TrimEnd('/') : "";

        var load = RoundButton("", "Listar tópicos (Enter)");
        async Task Load()
        {
            if (!load.IsEnabled) return;
            load.IsEnabled = false;
            status.Text = "Buscando tópicos...";
            try
            {
                var env = url.Text;
                var list = await Task.Run(() => service.ListActiveAsync(env));
                topics.Clear();
                foreach (var t in list) topics.Add(t);
                status.Text = $"{list.Count} tópico(s) ativo(s).";
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[ConsentTopics] Falha");
                status.Text = $"✗ {ex.Message}";
            }
            finally { load.IsEnabled = true; }
        }
        load.Click += async (_, _) => await Load();
        url.KeyDown += async (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) await Load(); };

        var export = Secondary("Exportar", "");
        export.Click += (_, _) =>
        {
            if (topics.Count == 0) { status.Text = "Nada para exportar: liste os tópicos primeiro."; return; }
            if (ToolsUiFactory.PickSaveFile($"topicos_{DateTime.Now:yyyyMMdd_HHmm}.xlsx") is not { } path) return;
            try
            {
                var t = new DataTable("Tópicos");
                t.Columns.Add("Nome"); t.Columns.Add("Finalidade"); t.Columns.Add("Id");
                foreach (var c in topics) t.Rows.Add(c.Name, c.Purpose, c.Id);
                TabularFile.Save(t, path);
                status.Text = $"✓ Exportado: {path}";
            }
            catch (Exception ex) { Log.Warning(ex, "[ConsentTopics] Exportar"); status.Text = $"✗ {ex.Message}"; }
        };

        var list = CardList(CardTemplate(nameof(ConsentTopic.Name), sub: nameof(ConsentTopic.Purpose)), topics);
        var body = new DockPanel();
        var header = Header(status, export);
        DockPanel.SetDock(header, Dock.Top); body.Children.Add(header);
        body.Children.Add(WithEmpty(list, EmptyState("", "Os tópicos de consentimento ativos aparecem aqui."), () => topics.Count == 0, topics));

        return Page(null, body, CommandBar("", url, load));
    }
}
