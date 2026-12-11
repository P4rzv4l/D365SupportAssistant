// =============================================================================
//  DiagnosticsPanels.cs — Telas do grupo "Diagnóstico": falhas de fluxos,
//  Plugin Trace Log, system jobs e auditoria de registro. Todas seguem o
//  mesmo molde (ambiente + período na barra de comando, cartões com busca,
//  detalhe ao lado e exportar), montado em Screen<T>.
// =============================================================================

using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Services.Tools;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using Serilog;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections;

public sealed class DiagnosticsPanels(DiagnosticsService service, AppSettings cfg)
{
    private static readonly (string Label, TimeSpan Span)[] Windows =
        [("Última hora", TimeSpan.FromHours(1)), ("24 horas", TimeSpan.FromHours(24)), ("7 dias", TimeSpan.FromDays(7))];

    /// <summary>O que cada tela recebe para montar suas ações.</summary>
    private sealed class Ctx<T>
    {
        public required ObservableCollection<T> Items { get; init; }
        public required ListBox List { get; init; }
        public required TextBlock Status { get; init; }
        public required Func<Task> Reload { get; init; }
        public required Func<string> Env { get; init; }
        public IEnumerable<T> Selected => List.SelectedItems.Cast<T>();
    }

    // ── Falhas de fluxos ──────────────────────────────────────────────────────

    public UIElement FlowRuns()
    {
        string? envId = null;
        return Screen<FlowRunFailure>("", "Execuções de cloud flows com falha (tabela Flow Run).",
            "As execuções com falha aparecem aqui.",
            CardTemplate(nameof(FlowRunFailure.FlowName), right: nameof(FlowRunFailure.When), sub: nameof(FlowRunFailure.Summary)),
            (env, w) => service.FailedFlowRunsAsync(env, w),
            r => r.FlowName + " " + r.ErrorMessage + " " + r.ErrorCode,
            r => (r.FlowName, $"{r.Start:dd/MM/yyyy HH:mm:ss} · {r.ErrorCode} · execução {r.RunName}", r.ErrorMessage),
            [("Fluxo", r => r.FlowName), ("Início", r => r.Start.ToString("g")), ("Código", r => r.ErrorCode), ("Erro", r => r.ErrorMessage), ("Execução", r => r.RunName), ("Id do fluxo", r => r.WorkflowId)],
            "falhas_fluxos",
            ctx =>
            {
                var resubmit = Secondary("Reenviar", "");
                resubmit.ToolTip = "Reenvia as execuções selecionadas pela API do Power Automate (pede login do Power Platform na 1ª vez)";
                resubmit.Click += async (_, _) =>
                {
                    var runs = ctx.Selected.ToList();
                    if (runs.Count == 0) { ctx.Status.Text = "Selecione uma ou mais execuções."; return; }
                    if (MessageBox.Show($"Reenviar {runs.Count} execução(ões)? O fluxo roda de novo com os mesmos dados do gatilho.", "Reenviar",
                            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                    resubmit.IsEnabled = false;
                    var env = ctx.Env();
                    var failed = new List<string>();
                    try
                    {
                        for (var i = 0; i < runs.Count; i++)
                        {
                            ctx.Status.Text = $"Reenviando {i + 1} de {runs.Count}...";
                            var r = runs[i];
                            try { await Task.Run(() => service.ResubmitAsync(env, r)); }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                Log.Warning(ex, "[Diagnostics] Reenviar {Run}", r.RunName);
                                failed.Add($"{r.FlowName}: {ex.Message}");
                            }
                        }
                        ctx.Status.Text = failed.Count == 0
                            ? $"✓ {runs.Count} execução(ões) reenviada(s). As novas aparecem em alguns segundos."
                            : $"✗ {runs.Count - failed.Count} reenviada(s), {failed.Count} com erro. {failed[0]}";
                    }
                    finally { resubmit.IsEnabled = true; }
                };

                var open = Secondary("Abrir no Power Automate", "");
                open.ToolTip = "Abre a execução no Power Automate";
                open.Click += async (_, _) =>
                {
                    var runs = ctx.Selected.Take(10).ToList();
                    if (runs.Count == 0) { ctx.Status.Text = "Selecione uma ou mais execuções."; return; }
                    try
                    {
                        var env = ctx.Env();
                        envId ??= await Task.Run(() => service.EnvironmentIdAsync(env));
                        foreach (var r in runs)
                            Process.Start(new ProcessStartInfo(DiagnosticsService.RunUrl(envId, r)) { UseShellExecute = true });
                    }
                    catch (Exception ex) { Log.Warning(ex, "[Diagnostics] Abrir execução"); ctx.Status.Text = $"✗ {ex.Message}"; }
                };
                return [resubmit, open];
            },
            onEnvChanged: () => envId = null);
    }

    // ── Plugin Trace Log ──────────────────────────────────────────────────────

    public UIElement PluginTraces()
    {
        var onlyErrors = Chip("Só com exceção");
        onlyErrors.IsChecked = true;
        return Screen<PluginTrace>("", "Plugin Trace Log (precisa do rastreamento ligado em Configurações do sistema).",
            "Os registros do Plugin Trace Log aparecem aqui.",
            CardTemplate(nameof(PluginTrace.TypeName), nameof(PluginTrace.Kind), nameof(PluginTrace.When), nameof(PluginTrace.Sub),
                [("Erro", AppTheme.Red), ("OK", AppTheme.Green)], badgeWidth: 44),
            (env, w) => service.PluginTracesAsync(env, w, onlyErrors.IsChecked == true),
            t => $"{t.TypeName} {t.Message} {t.Entity} {t.Exception} {t.CorrelationId}",
            t => (t.TypeName, $"{t.CreatedOn:dd/MM/yyyy HH:mm:ss} · {t.Message} · {t.Entity} · {t.Mode} · {t.DurationMs} ms · correlação {t.CorrelationId}",
                  (t.HasError ? "── Exceção ──\n" + t.Exception + "\n\n" : "") + "── Trace ──\n" + t.MessageBlock),
            [("Plugin", t => t.TypeName), ("Mensagem", t => t.Message), ("Tabela", t => t.Entity), ("Data", t => t.CreatedOn.ToString("g")),
             ("Duração (ms)", t => t.DurationMs.ToString()), ("Modo", t => t.Mode), ("Exceção", t => t.Exception), ("Trace", t => t.MessageBlock)],
            "plugin_trace",
            extraFilter: onlyErrors);
    }

    // ── System jobs ───────────────────────────────────────────────────────────

    public UIElement SystemJobs()
    {
        return Screen<SystemJob>("", "System jobs suspensos, com falha no período ou parados há mais de 1 hora. Selecione vários com Ctrl/Shift.",
            "Os jobs com problema aparecem aqui.",
            CardTemplate(nameof(SystemJob.Name), nameof(SystemJob.Status), nameof(SystemJob.When), nameof(SystemJob.Sub),
                [("Com falha", AppTheme.Red), ("Failed", AppTheme.Red), ("Aguardando", AppTheme.Yellow), ("Waiting", AppTheme.Yellow),
                 ("Em andamento", AppTheme.Blue), ("In Progress", AppTheme.Blue)], badgeWidth: 90),
            (env, w) => service.ProblemJobsAsync(env, w),
            j => $"{j.Name} {j.Operation} {j.Status} {j.Regarding} {j.Error}",
            j => (j.Name, $"{j.CreatedOn:dd/MM/yyyy HH:mm:ss} · {j.Operation} · {j.Status}{(j.Regarding.Length > 0 ? " · " + j.Regarding : "")} · {j.Id}", j.Error),
            [("Nome", j => j.Name), ("Operação", j => j.Operation), ("Situação", j => j.Status), ("Criado", j => j.CreatedOn.ToString("g")),
             ("Referente a", j => j.Regarding), ("Erro", j => j.Error), ("Id", j => j.Id.ToString())],
            "system_jobs",
            ctx =>
            {
                Button Act(string text, string glyph, bool resume, Func<SystemJob, bool> allowed, string verb)
                {
                    var b = Secondary(text, glyph);
                    b.Click += async (_, _) =>
                    {
                        var jobs = ctx.Selected.Where(allowed).ToList();
                        if (jobs.Count == 0) { ctx.Status.Text = $"Selecione jobs que podem ser {verb}."; return; }
                        if (MessageBox.Show($"{text} {jobs.Count} job(s)?", text, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                        try
                        {
                            var env = ctx.Env();
                            var errors = await Task.Run(() => service.SetJobsAsync(env, jobs.Select(j => j.Id), resume));
                            await ctx.Reload();
                            ctx.Status.Text = errors.Count == 0
                                ? $"✓ {jobs.Count} job(s) {verb}."
                                : $"✗ {errors.Count} de {jobs.Count} falharam: {errors[0]}";
                        }
                        catch (Exception ex) { Log.Warning(ex, "[Diagnostics] Jobs"); ctx.Status.Text = $"✗ {ex.Message}"; }
                    };
                    return b;
                }
                return [Act("Retomar", "", true, j => j.CanResume, "retomados"), Act("Cancelar", "", false, j => j.CanCancel, "cancelados")];
            });
    }

    // ── Auditoria ─────────────────────────────────────────────────────────────

    public UIElement Audit()
    {
        var record = Borderless(null, "GUID do registro ou o link dele copiado do navegador", 16);
        return Screen<AuditChange>("", "Histórico de auditoria do registro: quem mudou cada campo, com o valor antes e depois.",
            "As mudanças do registro aparecem aqui (a auditoria precisa estar ligada na tabela).",
            CardTemplate(nameof(AuditChange.Field), nameof(AuditChange.Action), nameof(AuditChange.When), nameof(AuditChange.Sub),
                [("Create", AppTheme.Green), ("Criar", AppTheme.Green), ("Update", AppTheme.Blue), ("Atualizar", AppTheme.Blue),
                 ("Delete", AppTheme.Red), ("Excluir", AppTheme.Red)], badgeWidth: 70),
            (env, _) => service.AuditAsync(env, record.Text),
            a => $"{a.Field} {a.User} {a.OldValue} {a.NewValue}",
            a => (a.Field.Length > 0 ? a.Field : a.Action, $"{a.CreatedOn:dd/MM/yyyy HH:mm:ss} · {a.User} · {a.Action}",
                  $"── Antes ──\n{a.OldValue}\n\n── Depois ──\n{a.NewValue}"),
            [("Data", a => a.CreatedOn.ToString("g")), ("Usuário", a => a.User), ("Ação", a => a.Action), ("Campo", a => a.Field),
             ("Antes", a => a.OldValue), ("Depois", a => a.NewValue)],
            "auditoria",
            mainField: record);
    }

    // ── Molde comum ───────────────────────────────────────────────────────────

    private UIElement Screen<T>(string glyph, string intro, string empty, DataTemplate template,
        Func<string, TimeSpan, Task<List<T>>> load, Func<T, string> searchText,
        Func<T, (string Title, string Meta, string Text)> detail,
        (string Name, Func<T, string> Get)[] columns, string fileName,
        Func<Ctx<T>, UIElement[]>? actions = null, Action? onEnvChanged = null,
        UIElement? extraFilter = null, TextBox? mainField = null)
    {
        var items = new ObservableCollection<T>();
        var status = Status(text: intro);
        var url = Borderless(null, "URL do ambiente, ex.: https://org.crm2.dynamics.com", mainField is null ? 16 : 14);
        url.Text = cfg.Dataverse.IsConfigured ? cfg.Dataverse.Url.TrimEnd('/') : "";
        url.TextChanged += (_, _) => onEnvChanged?.Invoke();
        var window = Windows[1].Span;

        var go = RoundButton("", "Buscar (Enter)");
        async Task Load()
        {
            if (!go.IsEnabled) return;
            go.IsEnabled = false;
            status.Text = "Buscando...";
            try
            {
                var (env, w) = (url.Text, window);
                var list = await Task.Run(() => load(env, w));
                items.Clear();
                foreach (var i in list) items.Add(i);
                status.Text = list.Count == 0 ? "Nada encontrado." : $"{list.Count} item(ns){(list.Count >= 500 ? " (mostrando os 500 mais recentes)" : "")}.";
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[Diagnostics] Falha");
                status.Text = $"✗ {ex.Message}";
            }
            finally { go.IsEnabled = true; }
        }
        go.Click += async (_, _) => await Load();
        url.KeyDown += async (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) await Load(); };

        var fields = new StackPanel();
        if (mainField is not null)
        {
            mainField.KeyDown += async (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) await Load(); };
            fields.Children.Add(mainField);
            fields.Children.Add(SubField("", url));
        }
        else fields.Children.Add(url);

        // Período e filtros (auditoria não tem período: traz o histórico todo do registro).
        var filters = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        if (mainField is null)
            ChipGroup(Windows.Select(w => w.Label).ToList(), 1, i => window = Windows[i].Span, filters);
        if (extraFilter is FrameworkElement ef) { ef.Margin = new Thickness(12, 0, 6, 6); filters.Children.Add(ef); }
        if (filters.Children.Count > 0) fields.Children.Add(filters);

        // Busca local nos resultados.
        var view = CollectionViewSource.GetDefaultView(items);
        var search = Borderless(null, "Filtrar resultados...", 13);
        view.Filter = o => search.Text.Length == 0 || searchText((T)o).Contains(search.Text, StringComparison.OrdinalIgnoreCase);
        search.TextChanged += (_, _) => view.Refresh();
        var searchBox = Panel(search, 0);
        searchBox.Padding = new Thickness(14, 8, 14, 8);
        searchBox.CornerRadius = new CornerRadius(12);
        searchBox.Margin = new Thickness(0, 0, 0, 10);

        var list = CardList(template, view);
        list.SelectionMode = SelectionMode.Extended;
        var pane = new DetailPane("Selecione um item para ver o detalhe completo.");
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is T t) { var (ti, me, tx) = detail(t); pane.Show(ti, me, tx); }
            else pane.Clear();
        };

        var export = Secondary("Exportar", "");
        export.Click += (_, _) =>
        {
            if (items.Count == 0) { status.Text = "Nada para exportar: faça uma busca primeiro."; return; }
            if (ToolsUiFactory.PickSaveFile($"{fileName}_{DateTime.Now:yyyyMMdd_HHmm}.xlsx") is not { } path) return;
            try
            {
                var t = new DataTable(fileName);
                foreach (var c in columns) t.Columns.Add(c.Name);
                foreach (var i in view.Cast<T>()) t.Rows.Add(columns.Select(c => (object)c.Get(i)).ToArray());
                TabularFile.Save(t, path);
                status.Text = $"✓ Exportado: {path}";
            }
            catch (Exception ex) { Log.Warning(ex, "[Diagnostics] Exportar"); status.Text = $"✗ {ex.Message}"; }
        };

        var ctx = new Ctx<T> { Items = items, List = list, Status = status, Reload = Load, Env = () => url.Text };
        var acts = (actions?.Invoke(ctx) ?? []).Append(export).ToArray();

        var main = new DockPanel();
        var header = Header(status, acts);
        DockPanel.SetDock(header, Dock.Top); main.Children.Add(header);
        DockPanel.SetDock(searchBox, Dock.Top); main.Children.Add(searchBox);
        main.Children.Add(WithEmpty(list, EmptyState(glyph, empty), () => items.Count == 0, items));

        return Page(null, Split(main, pane.Root), CommandBar(glyph, fields, go));
    }
}
