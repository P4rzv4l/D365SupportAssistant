// =============================================================================
//  DataversePanels.cs — Ferramentas de dados ligadas a um ambiente:
//  Metadados (tabelas, colunas, relacionamentos, option sets), FetchXML
//  (executar, exportar e converter para OData/Web API) e Importar dados
//  (CSV/Excel/JSON com mapeamento de colunas). Mesmo visual do DataPanel.
// =============================================================================

using D365Assistant.Core.Services.Tools;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using Serilog;
using System.Data;
using System.IO;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections;

/// <summary>URL do ambiente (barra de comando) + busca e escolha da tabela (opções do DataPanel).</summary>
internal sealed class EnvTablePicker
{
    private readonly BulkUpdateService _bulk;
    private readonly TextBox _url;
    private readonly TextBox _search = ToolsUiFactory.InputBox();
    private DataPanel _p = null!;

    public readonly ComboBox Table = new() { Width = 320, IsEnabled = false, DisplayMemberPath = nameof(TableInfo.Display) };
    public readonly Border Bar;
    public string Env { get; private set; } = "";
    public List<TableInfo> Tables { get; private set; } = [];
    public TableInfo? Selected => Table.SelectedItem as TableInfo;
    public string Url => _url.Text.Trim();
    public event Action? Connected;

    public EnvTablePicker(BulkUpdateService bulk, string defaultUrl)
    {
        _bulk = bulk;
        _url = Borderless(null, "URL do ambiente (ex.: https://org.crm2.dynamics.com)", onEnter: () => _ = ConnectAsync());
        _url.Text = defaultUrl;
        var connect = Primary("Conectar");
        connect.Click += async (_, _) => await ConnectAsync();
        Bar = CommandBar("", _url, connect);
        _search.Width = 180;
        _search.ToolTip = "Filtra a lista pelo nome ou nome lógico";
        _search.TextChanged += (_, _) => Fill();
    }

    /// <summary>Liga ao painel (status) e põe busca + tabela nas opções.</summary>
    public void Attach(DataPanel p)
    {
        _p = p;
        p.Option("Buscar tabela", _search);
        p.Option("Tabela", Table);
    }

    private async Task ConnectAsync()
    {
        var env = Url;
        if (await _p.RunTaskAsync("Carregando tabelas...", () => _bulk.ListTablesAsync(env, null)) is not { } tables) return;
        (Env, Tables) = (env, tables);
        Fill();
        Table.IsEnabled = true;
        _p.Status.Text = $"{tables.Count} tabela(s). Escolha uma.";
        Connected?.Invoke();
    }

    private void Fill()
    {
        var q = _search.Text.Trim();
        var keep = Selected;
        Table.ItemsSource = Tables.Where(t => q.Length == 0 || t.Display.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
        if (keep is not null) Table.SelectedItem = keep;
    }

    public void SetUrl(string url) => _url.Text = url;

    public void Select(string logicalName)
    {
        _search.Text = "";
        Table.SelectedItem = Tables.FirstOrDefault(t => t.LogicalName == logicalName);
    }
}

public static class MetadataPanel
{
    private static readonly string[] Views = ["Tabelas", "Colunas", "Relacionamentos", "Option sets"];

    public static UIElement Build(DataExplorerService svc, BulkUpdateService bulk, string defaultUrl)
    {
        var picker = new EnvTablePicker(bulk, defaultUrl);
        var p = new DataPanel(picker.Bar, "Conecte no ambiente para ver as tabelas.",
            "", "Tabelas, colunas, relacionamentos e option sets aparecem aqui.");
        picker.Attach(p);

        var cache = new Dictionary<(string Table, int View), DataTable>();
        DataTable? tables = null, current = null;
        var view = 0;
        var search = ToolsUiFactory.InputBox();
        search.Width = 220;
        search.ToolTip = "Procura em todas as colunas da lista";
        WrapPanel chips = null!;

        void Pick(int i)
        {
            view = i;
            foreach (ToggleButton c in chips.Children) c.IsChecked = chips.Children.IndexOf(c) == i;
        }

        void ApplyFilter()
        {
            if (current is null) return;
            var q = Regex.Replace(search.Text.Trim(), @"[\[\]\*%]", "[$0]").Replace("'", "''");
            current.DefaultView.RowFilter = q.Length == 0 ? "" :
                string.Join(" OR ", current.Columns.Cast<DataColumn>().Select(c => $"[{c.ColumnName}] LIKE '%{q}%'"));
            var t = picker.Selected;
            p.Status.Text = $"{Views[view]}{(view > 0 && t is not null ? $" de {t.Display}" : "")}: {current.DefaultView.Count} de {current.Rows.Count}"
                            + (view == 0 ? " · dois cliques numa tabela abrem as colunas." : "");
        }

        async Task ShowView()
        {
            if (view == 0)
            {
                if (picker.Tables.Count == 0) { p.Status.Text = "Conecte no ambiente primeiro."; return; }
                current = tables ??= TablesTable(picker.Tables);
            }
            else
            {
                if (picker.Selected is not { } t) { p.Status.Text = "Escolha uma tabela."; return; }
                var key = (t.LogicalName, view);
                if (!cache.TryGetValue(key, out var loaded))
                {
                    var (env, v) = (picker.Env, view);
                    loaded = await p.RunTaskAsync($"Carregando {Views[v].ToLowerInvariant()} de {t.Display}...", () => Load(svc, env, t.LogicalName, v));
                    if (loaded is null) return;
                    cache[key] = loaded;
                }
                current = loaded;
            }
            ApplyFilter();
            p.Show(current);
        }

        chips = ChipGroup(Views, 0, async i => { view = i; await ShowView(); });
        picker.Connected += async () => { cache.Clear(); tables = null; Pick(0); await ShowView(); };
        picker.Table.SelectionChanged += async (_, _) =>
        {
            if (picker.Selected is null) return;
            if (view == 0) Pick(1);
            await ShowView();
        };
        p.Grid.MouseDoubleClick += (_, _) =>
        {
            if (view == 0 && p.Grid.SelectedItem is DataRowView r) picker.Select((string)r["Nome lógico"]);
        };
        search.TextChanged += (_, _) => ApplyFilter();

        var export = Secondary("Exportar lista", "");
        export.Click += async (_, _) => await p.ExportAsync(current?.TableName ?? "metadados", () => current?.DefaultView.ToTable());
        var exportAll = Secondary("Exportar tabela (Excel)", "");
        exportAll.ToolTip = "Colunas, relacionamentos e option sets da tabela escolhida, uma aba cada";
        exportAll.Click += async (_, _) =>
        {
            if (picker.Selected is not { } t) { p.Status.Text = "Escolha uma tabela."; return; }
            if (ToolsUiFactory.PickSaveFile($"metadados_{t.LogicalName}.xlsx", "Excel (*.xlsx)|*.xlsx") is not { } path) return;
            var env = picker.Env;
            var saved = await p.RunTaskAsync("Exportando metadados...", async () =>
            {
                var sheets = new List<DataTable>();
                for (var v = 1; v < Views.Length; v++) sheets.Add(await Load(svc, env, t.LogicalName, v));
                await Task.Run(() => TabularFile.SaveWorkbook(sheets, path));
                return $"✓ Exportado: {path}";
            });
            if (saved is not null) p.Status.Text = saved;
        };

        chips.VerticalAlignment = VerticalAlignment.Bottom;
        p.Option("Ver", chips);
        p.Option("Procurar na lista", search);
        p.Action(export);
        p.Action(exportAll);
        return p.Root;
    }

    private static Task<DataTable> Load(DataExplorerService svc, string env, string table, int view) => view switch
    {
        1 => svc.ColumnsAsync(env, table),
        2 => svc.RelationshipsAsync(env, table),
        _ => svc.OptionSetsAsync(env, table),
    };

    private static DataTable TablesTable(IEnumerable<TableInfo> tables)
    {
        var t = new DataTable("Tabelas");
        foreach (var c in new[] { "Nome", "Nome lógico", "Entity set", "ID primário", "Campo nome" }) t.Columns.Add(c);
        foreach (var x in tables) t.Rows.Add(x.Name, x.LogicalName, x.EntitySet, x.PrimaryId, x.PrimaryName);
        return t;
    }
}

public static class FetchXmlPanel
{
    private const string Sample = """
        <fetch top="50">
          <entity name="account">
            <attribute name="name" />
            <attribute name="accountnumber" />
            <filter>
              <condition attribute="statecode" operator="eq" value="0" />
            </filter>
            <order attribute="name" />
          </entity>
        </fetch>
        """;

    /// <summary>Carrega (ambiente, FetchXML) no editor; usado pelo histórico e pelos snippets.</summary>
    public static Action<string, string>? Load;

    public static UIElement Build(DataExplorerService svc, BulkUpdateService bulk, string defaultUrl)
    {
        var picker = new EnvTablePicker(bulk, defaultUrl);
        var editor = Mono(200);
        editor.Text = Sample;
        Load = (env, xml) => { if (env.Length > 0) picker.SetUrl(env); editor.Text = xml; };
        var urls = Mono(90);
        urls.IsReadOnly = true;
        urls.Visibility = Visibility.Collapsed;

        var run = Primary("Executar");
        var convert = Secondary("Converter para OData / Web API");
        var formatted = new CheckBox { Content = "Rótulos no lugar dos valores (lookups, opções, datas)", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
        var below = new StackPanel
        {
            Margin = new Thickness(0, 4, 0, 0),
            Children = { editor, Row(8, run, convert, formatted), urls },
        };
        ((FrameworkElement)below.Children[1]).Margin = new Thickness(0, 10, 0, 0);
        urls.Margin = new Thickness(0, 10, 0, 0);

        var p = new DataPanel(picker.Bar, "Escreva o FetchXML e clique em Executar. Conectar só é preciso para gerar o modelo de uma tabela.",
            "", "O resultado do FetchXML aparece aqui.", below);
        picker.Attach(p);
        DataTable? result = null;

        var template = Secondary("Gerar modelo");
        template.VerticalAlignment = VerticalAlignment.Bottom;
        template.Margin = new Thickness(0, 0, 0, 14);
        template.Click += (_, _) =>
        {
            if (picker.Selected is not { } t) { p.Status.Text = "Conecte e escolha uma tabela."; return; }
            editor.Text = DataExplorerService.Template(t.LogicalName, new[] { t.PrimaryId, t.PrimaryName }.Where(c => c.Length > 0));
        };
        p.Options.Children.Add(template);

        run.Click += async (_, _) =>
        {
            var (env, xml, fmt) = (picker.Url, editor.Text, formatted.IsChecked == true);
            if (await p.RunTaskAsync("Executando...", () => svc.RunFetchAsync(env, xml, fmt)) is not { } r) return;
            result = r.Table;
            p.Show(result);
            UsageHistory.Add(UsageEntry.Query, env, QueryTitle(xml), xml);
            p.Status.Text = $"{result.Rows.Count} registro(s) · {result.Columns.Count} coluna(s)"
                            + (r.More ? $" · há mais registros (parei em {result.Rows.Count}; use top/page ou um filtro)" : "");
        };

        convert.Click += async (_, _) =>
        {
            var (env, xml) = (picker.Url, editor.Text);
            if (await p.RunTaskAsync("Convertendo...", () => svc.ConvertAsync(env, xml)) is not { } u) return;
            urls.Text = $"OData:\n{u.OData ?? $"(não convertido: {u.ODataError})"}\n\nWeb API com FetchXML:\n{u.WebApi}";
            urls.Visibility = Visibility.Visible;
            p.Status.Text = u.OData is null ? "Só a URL com FetchXML: " + u.ODataError : "✓ URLs prontas para copiar.";
        };

        var export = Secondary("Exportar", "");
        export.ToolTip = "Excel, CSV ou JSON";
        export.Click += async (_, _) => await p.ExportAsync(result?.TableName ?? "fetchxml", () => result);
        p.Action(export);
        return p.Root;
    }

    /// <summary>"account: name, accountnumber" para mostrar a consulta no histórico.</summary>
    internal static string QueryTitle(string xml)
    {
        try
        {
            var doc = DataExplorerService.ParseFetch(xml, out var entity);
            var cols = doc.Descendants("attribute").Select(a => (string?)a.Attribute("name")).OfType<string>().Take(4).ToList();
            return cols.Count == 0 ? entity : $"{entity}: {string.Join(", ", cols)}";
        }
        catch (Exception) { return "FetchXML"; }
    }

    internal static TextBox Mono(double height)
    {
        var t = ToolsUiFactory.InputBox();
        t.AcceptsReturn = true;
        t.AcceptsTab = true;
        t.Height = height;
        t.FontFamily = new FontFamily(MonoFont);
        t.FontSize = 12.5;
        t.TextWrapping = TextWrapping.Wrap;
        t.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        t.VerticalContentAlignment = VerticalAlignment.Top;
        return t;
    }
}

public static class ImportDataPanel
{
    private static readonly string[] Modes = ["Criar", "Atualizar pelo ID", "Criar ou atualizar pelo ID"];
    private const int TestBatch = 10;

    public static UIElement Build(DataExplorerService svc, BulkUpdateService bulk, string defaultUrl)
    {
        var picker = new EnvTablePicker(bulk, defaultUrl);
        var open = Secondary("Abrir arquivo", "");
        var fileBar = DataPanel.FileBar("Abra o arquivo com os dados", out var name, out var detail, open);
        fileBar.Margin = new Thickness(0, 12, 0, 0);
        var mapping = new WrapPanel();
        var mapHint = Hint("Conecte, escolha a tabela e abra o arquivo: cada coluna do arquivo ganha um campo de destino aqui. Lookup aceita o GUID, o nome principal ou uma chave alternativa do destino.");
        mapHint.Margin = new Thickness(2, 0, 0, 10);
        var below = new StackPanel { Children = { Title("Mapeamento", 13), mapHint, mapping } };
        below.Children[0].SetValue(FrameworkElement.MarginProperty, new Thickness(2, 6, 0, 2));

        var p = new DataPanel(new StackPanel { Children = { picker.Bar, fileBar } },
            "Importa linhas de um JSON, Excel ou CSV para uma tabela do Dataverse.",
            "", "As linhas do arquivo e o resultado da importação aparecem aqui.", below);
        picker.Attach(p);

        DataTable? data = null, result = null;
        List<FieldInfo> fields = [];
        var mode = ImportMode.Create;
        var idCol = DataPanel.Combo(200);
        idCol.ToolTip = "Para atualizar: a coluna com o GUID do registro. Para criar: opcional (o registro nasce com esse ID).";

        void RebuildMapping()
        {
            mapping.Children.Clear();
            if (data is null || fields.Count == 0) return;
            foreach (DataColumn c in data.Columns)
            {
                var combo = new ComboBox { Width = 220, Tag = c.ColumnName };
                combo.Items.Add(new ComboBoxItem { Content = "(ignorar)" });
                foreach (var f in fields)
                    combo.Items.Add(new ComboBoxItem { Content = f.Targets is { } tg ? $"{f.Display} → {string.Join("/", tg)}" : f.Display, Tag = f });
                // Lookup: por onde achar o registro de destino (Tag = atributos da chave; null = nome principal ou GUID).
                var by = new ComboBox { Width = 220, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed,
                                        ToolTip = "Como achar o registro de destino. Chave com vários campos: valores separados por |" };
                combo.SelectionChanged += async (_, _) =>
                {
                    by.Items.Clear();
                    if ((combo.SelectedItem as ComboBoxItem)?.Tag is not FieldInfo { Targets: { Count: > 0 } targets }) { by.Visibility = Visibility.Collapsed; return; }
                    by.Items.Add(new ComboBoxItem { Content = "Por nome principal ou GUID" });
                    by.SelectedIndex = 0;
                    by.Visibility = Visibility.Visible;
                    if (targets.Count != 1) return;
                    var env = picker.Env;
                    try
                    {
                        var target = await Task.Run(() => svc.LookupTargetAsync(env, targets[0]));
                        foreach (var k in target.Keys.Where(k => !k.Attributes.SequenceEqual([target.PrimaryName])))
                            by.Items.Add(new ComboBoxItem { Content = $"Por {k.Label}", Tag = k.Attributes });
                    }
                    catch (Exception ex) { Log.Warning(ex, "[Import] Chaves de {Target}", targets[0]); }
                };
                var match = fields.FirstOrDefault(f => string.Equals(f.LogicalName, c.ColumnName, StringComparison.OrdinalIgnoreCase)
                                                    || string.Equals(f.Name, c.ColumnName, StringComparison.CurrentCultureIgnoreCase));
                combo.SelectedIndex = match is null ? 0 : fields.IndexOf(match) + 1;
                var field = Field(c.ColumnName, combo, 10);
                field.Children.Add(by);
                field.Margin = new Thickness(0, 0, 14, 10);
                mapping.Children.Add(field);
            }
        }

        void RefreshIdColumn()
        {
            if (data is null) return;
            var cols = data.Columns.Cast<DataColumn>().Select(c => c.ColumnName).ToList();
            idCol.ItemsSource = new[] { "(nenhuma)" }.Concat(cols).ToList();
            var pk = picker.Selected?.PrimaryId;
            idCol.SelectedItem = cols.FirstOrDefault(c => string.Equals(c, pk, StringComparison.OrdinalIgnoreCase)) ?? "(nenhuma)";
        }

        picker.Table.SelectionChanged += async (_, _) =>
        {
            fields = [];
            RebuildMapping();
            if (picker.Selected is not { } t) return;
            var env = picker.Env;
            if (await p.RunTaskAsync($"Carregando campos de {t.Display}...", () => bulk.ListFieldsAsync(env, t.LogicalName)) is not { } all) return;
            fields = all.Where(f => f.CanUpdate || f.Targets is { Count: > 0 }).ToList();
            RebuildMapping();
            RefreshIdColumn();
            p.Status.Text = data is null ? $"{fields.Count} campo(s) graváveis. Abra o arquivo." : "Confira o mapeamento e clique em Importar.";
        };

        open.Click += async (_, _) =>
        {
            if (await p.OpenAsync() is not var (t, path)) return;
            data = t;
            result = null;
            DataPanel.ShowFile(name, detail, path, t);
            p.Show(t);
            RebuildMapping();
            RefreshIdColumn();
            p.Status.Text = fields.Count == 0 ? "Agora conecte e escolha a tabela de destino." : "Confira o mapeamento e clique em Importar.";
        };

        var modes = ChipGroup(Modes, 0, i => mode = (ImportMode)i);
        modes.VerticalAlignment = VerticalAlignment.Bottom;

        CancellationTokenSource? abortCts = null;
        var import = Primary("Importar");
        import.VerticalAlignment = VerticalAlignment.Bottom;
        import.Margin = new Thickness(0, 0, 0, 14);
        // Enquanto envia: trava a tela, menos o Abortar, que para o envio na hora.
        var abort = AppTheme.Button("Abortar", AppTheme.Btn.Danger);
        abort.VerticalAlignment = VerticalAlignment.Bottom;
        abort.Margin = import.Margin;
        abort.Visibility = Visibility.Collapsed;
        abort.ToolTip = "Para a importação agora. O que já foi gravado continua gravado.";
        abort.Click += (_, _) =>
        {
            abortCts?.Cancel();
            abort.IsEnabled = false;
            p.Status.Text = "Abortando...";
        };
        void Sending(bool on)
        {
            foreach (var e in new UIElement[] { picker.Bar, fileBar, below, modes, idCol }) e.IsEnabled = !on;
            import.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            abort.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            abort.IsEnabled = true;
        }

        import.Click += async (_, _) =>
        {
            if (picker.Selected is not { } table || data is null) { p.Status.Text = "Conecte, escolha a tabela e abra o arquivo."; return; }
            var chosen = mapping.Children.OfType<StackPanel>()
                .Select(s => (Combo: (ComboBox)s.Children[1], By: (ComboBox)s.Children[2]))
                .Where(x => (x.Combo.SelectedItem as ComboBoxItem)?.Tag is FieldInfo)
                .Select(x => (Column: (string)x.Combo.Tag, Field: (FieldInfo)((ComboBoxItem)x.Combo.SelectedItem).Tag, Key: (x.By.SelectedItem as ComboBoxItem)?.Tag as string[]))
                .ToList();
            var map = chosen.Select(x => (x.Column, x.Field)).ToList();
            var idColumn = idCol.SelectedIndex > 0 ? idCol.SelectedItem as string : null;

            // Lookups: resolve cada valor distinto no destino antes de montar as linhas.
            var lookups = new Dictionary<string, Dictionary<string, LookupBind>>();
            foreach (var (col, f, key) in chosen.Where(x => x.Field.Targets is { Count: > 0 }))
            {
                var values = data.Rows.Cast<DataRow>().Select(r => r[col]?.ToString() ?? "").ToList();
                var lenv = picker.Env;
                if (await p.RunTaskAsync($"Resolvendo {f.Display}...", () => svc.ResolveLookupAsync(lenv, table.LogicalName, f, key, values)) is not { } binds) return;
                lookups[col] = binds;
            }
            List<(int Row, Guid Id, JsonObject Body)> ok;
            List<(int Row, string Error)> errors;
            try { (ok, errors) = DataExplorerService.BuildImport(data, map, idColumn, mode, table.PrimaryId, lookups); }
            catch (ArgumentException ex) { p.Status.Text = $"✗ {ex.Message}"; return; }

            result = ResultTable(errors.Select(e => (e.Row, "Não enviada", e.Error)));
            if (ok.Count == 0) { p.Show(result); p.Status.Text = "✗ Nenhuma linha válida para enviar. Veja os erros."; return; }

            var question = $"Ambiente: {picker.Env}\nTabela: {table.Display}\nModo: {Modes[(int)mode]}\n\n" +
                           $"{ok.Count} registro(s) serão gravados." +
                           (ok.Count > TestBatch ? $"\nPrimeiro vão só {TestBatch} (lote de teste); o resto espera sua confirmação." : "") +
                           (errors.Count > 0 ? $"\n{errors.Count} linha(s) com erro ficam de fora." : "") + "\n\nContinuar?";
            if (MessageBox.Show(question, "Importar dados", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                p.Show(result);
                p.Status.Text = "Nada foi gravado.";
                return;
            }

            // Criar: Id vazio vira POST. Atualizar: If-Match * (nunca cria). Upsert: PATCH sem If-Match.
            var items = ok.Select(o => (o.Id, o.Body, mode == ImportMode.Update ? "*" : "")).ToList();
            // Segurança: primeiro um lote de teste pequeno; o resto só vai se ele passar sem erro e o usuário confirmar.
            var test = Math.Min(TestBatch, items.Count);
            var start = 0;
            var failures = new List<BulkFailure>();
            var progress = new Progress<(int Done, int Failed)>(x => p.Status.Text = $"Enviando... {start + x.Done} de {items.Count} ({failures.Count + x.Failed} com erro)");
            var env = picker.Env;
            using var cts = new CancellationTokenSource();
            abortCts = cts;
            Sending(true);
            p.Status.Text = "Enviando lote de teste...";
            void Report(string head, int sent, int inFlight, string why)
            {
                foreach (var f in failures) result.Rows.Add(ok[f.Index].Row.ToString(), "Erro no envio", f.Error);
                for (var i = sent; i < sent + inFlight; i++)
                    result.Rows.Add(ok[i].Row.ToString(), "Incerta", "Abortado durante o envio deste lote: pode ter sido gravada. Confira no ambiente.");
                for (var i = sent + inFlight; i < ok.Count; i++)
                    result.Rows.Add(ok[i].Row.ToString(), "Não enviada", why);
                p.Show(result);
                p.Status.Text = $"{head} {sent - failures.Count} gravado(s) · {failures.Count} com erro no envio"
                                + (inFlight > 0 ? $" · {inFlight} incerta(s)" : "")
                                + $" · {ok.Count - sent - inFlight + errors.Count} não enviada(s)."
                                + (result.Rows.Count > 0 ? " As linhas com problema estão na lista." : "");
            }
            try
            {
                failures.AddRange(await Task.Run(() => bulk.UpdateAsync(env, table, items.Take(test).ToList(), progress, cts.Token)));
                start = test;
                if (test < items.Count)
                {
                    if (failures.Count > 0) { Report("✗ O lote de teste teve erro, parei antes do resto.", test, 0, "Não enviada: o lote de teste falhou."); return; }
                    var go = MessageBox.Show($"Lote de teste: {test} registro(s) gravados sem erro em {table.Display}.\n\n" +
                                             $"Confira no ambiente se ficaram como esperado.\n\nEnviar os {items.Count - test} restantes?",
                                             "Importar dados", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (go != MessageBoxResult.Yes) { Report("⏸ Parado após o lote de teste.", test, 0, "Não enviada: parou após o lote de teste."); return; }
                    p.Status.Text = "Enviando o restante...";
                    var rest = await Task.Run(() => bulk.UpdateAsync(env, table, items.Skip(test).ToList(), progress, cts.Token));
                    failures.AddRange(rest.Select(f => f with { Index = f.Index + test }));
                }
                Report("✓", items.Count, 0, "");
            }
            catch (BulkCancelledException c)
            {
                failures.AddRange(c.Failures.Select(f => f with { Index = f.Index + start }));
                Report("⏹ Abortado, nada foi desfeito.", start + c.Done, c.InFlight, "Importação abortada.");
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[Import] Falha no envio");
                p.Status.Text = $"✗ {ex.Message}";
            }
            finally
            {
                abortCts = null;
                Sending(false);
            }
        };

        var exportResult = Secondary("Exportar erros", "");
        exportResult.Click += async (_, _) => await p.ExportAsync("importacao_erros", () => result);

        p.Option("Modo", modes);
        p.Option("Coluna com o ID", idCol);
        p.Options.Children.Add(import);
        p.Options.Children.Add(abort);
        p.Action(exportResult);
        return p.Root;
    }

    private static DataTable ResultTable(IEnumerable<(int Row, string Status, string Error)> rows)
    {
        var t = new DataTable("Importação");
        t.Columns.Add("Linha do arquivo");
        t.Columns.Add("Situação");
        t.Columns.Add("Erro");
        foreach (var (row, status, error) in rows) t.Rows.Add(row.ToString(), status, error);
        return t;
    }
}
