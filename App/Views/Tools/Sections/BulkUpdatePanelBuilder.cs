// =============================================================================
//  BulkUpdatePanelBuilder.cs — Ferramenta "Edição em massa": ambiente/solução →
//  tabela → filtro → prévia → alteração, com backup obrigatório, confirmação
//  digitando a quantidade e restauração a partir do backup.
// =============================================================================

using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Services.Tools;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using Serilog;
using System.Data;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Condition = D365Assistant.Core.Services.Tools.Condition;

namespace D365Assistant.Views.Tools.Sections;

public sealed class BulkUpdatePanelBuilder(BulkUpdateService service, AppSettings cfg)
{
    private static readonly (string Label, string Op)[] Operators =
    [
        ("igual a", "eq"), ("diferente de", "ne"), ("contém", "like"), ("não contém", "not-like"),
        ("começa com", "begins-with"), ("está vazio", "null"), ("está preenchido", "not-null"),
        ("maior que", "gt"), ("menor que", "lt"), ("maior ou igual a", "ge"), ("menor ou igual a", "le"),
    ];

    private string _env = "";
    private List<TableInfo> _tables = [];
    private TableInfo? _table;
    private List<FieldInfo> _fields = [];
    private CancellationTokenSource? _cts;

    private readonly TextBlock _status = new() { FontSize = 12, Foreground = AppTheme.Brush(AppTheme.TextSub), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressBar _progress = new() { Height = 4, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed, Foreground = AppTheme.Brush(AppTheme.Accent), Background = AppTheme.Brush(AppTheme.Surface3), BorderThickness = new Thickness(0) };
    private readonly DataGrid _grid = ToolsUiFactory.DataGrid();
    private Grid _gridHost = null!;
    private readonly StackPanel _left = new();
    private readonly StackPanel _conditions = new();
    private readonly StackPanel _changes = new();
    private readonly TextBox _fetch = Multiline();
    private static TextBox Multiline() { var t = ToolsUiFactory.InputBox(); t.AcceptsReturn = true; t.Height = 120; t.FontFamily = new FontFamily("Consolas"); t.TextWrapping = TextWrapping.Wrap; t.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; t.VerticalContentAlignment = VerticalAlignment.Top; t.Visibility = Visibility.Collapsed; return t; }
    private readonly CheckBox _useFetch = new() { Content = "Colar um FetchXML no lugar das condições", Margin = new Thickness(0, 8, 0, 6) };
    private readonly TextBox _limit = ToolsUiFactory.InputBox();
    private readonly TextBox _batch = ToolsUiFactory.InputBox();
    private readonly Button _cancel = ToolsUiFactory.ActionButton("Cancelar", AppTheme.Surface3);

    public UIElement Build()
    {
        _useFetch.Checked += (_, _) => { _fetch.Visibility = Visibility.Visible; _conditions.Visibility = Visibility.Collapsed; };
        _useFetch.Unchecked += (_, _) => { _fetch.Visibility = Visibility.Collapsed; _conditions.Visibility = Visibility.Visible; };
        _limit.Text = BulkUpdateService.MaxRecords.ToString();
        _limit.Width = 90;
        _batch.Text = BulkUpdateService.BatchSize.ToString();
        _batch.Width = 90;
        _batch.ToolTip = $"Registros por requisição $batch (1 a {BulkUpdateService.MaxBatchSize}). Lote maior não é mais rápido no Dataverse; acima de 100 só ajuda em tabelas sem plugins pesados.";
        _cancel.Visibility = Visibility.Collapsed;
        _cancel.Margin = new Thickness(12, 0, 0, 0);
        _cancel.Click += (_, _) => _cts?.Cancel();
        _status.Text = "Conecte no ambiente para começar.";

        _left.Children.Add(EnvironmentCard());
        _left.Children.Add(FilterCard());
        _left.Children.Add(ChangeCard());

        var root = new Grid();
        // Formulário encolhe com a janela (480 fixos espremiam a prévia em telas menores).
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 340, MaxWidth = 520 });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star), MinWidth = 260 });
        root.Children.Add(new ScrollViewer { Content = _left, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 12, 0) });

        _status.FontSize = 13;
        _progress.Height = 2;
        _progress.Background = Brushes.Transparent;
        _cancel.FontWeight = FontWeights.Normal;
        _cancel.Padding = new Thickness(14, 7, 14, 7);
        var statusRow = new DockPanel { Margin = new Thickness(2, 0, 0, 10) };
        DockPanel.SetDock(_cancel, Dock.Right);
        statusRow.Children.Add(_cancel);
        statusRow.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _status, _progress } });
        var right = new DockPanel { Margin = new Thickness(14, 0, 0, 0) };
        DockPanel.SetDock(statusRow, Dock.Top);
        right.Children.Add(statusRow);
        _gridHost = ModernUi.WithEmpty(ModernUi.TablePanel(_grid),
            ModernUi.EmptyState("", "Monte o filtro e clique em Ver prévia: os registros que serão alterados aparecem aqui."),
            () => _grid.ItemsSource is null);
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(DataGrid))
            .AddValueChanged(_grid, (_, _) => ModernUi.Refresh(_gridHost));
        right.Children.Add(_gridHost);
        Grid.SetColumn(right, 1);
        root.Children.Add(right);
        return root;
    }

    // ── 1. Ambiente e tabela ──────────────────────────────────────────────────

    private Border EnvironmentCard()
    {
        var url = ToolsUiFactory.InputBox();
        url.Text = cfg.Dataverse.IsConfigured ? cfg.Dataverse.Url.TrimEnd('/') : "";
        url.ToolTip = "Ex: https://org.crm2.dynamics.com";
        var solution = new ComboBox { IsEnabled = false };
        var search = ToolsUiFactory.InputBox();
        search.ToolTip = "Filtra a lista de tabelas pelo nome";
        var table = new ComboBox { IsEnabled = false };

        var connect = ToolsUiFactory.ActionButton("Conectar", AppTheme.Primary);
        connect.Margin = new Thickness(8, 0, 0, 0);
        connect.Click += async (_, _) =>
        {
            var env = url.Text;
            var solutions = await Busy("Carregando soluções...", () => service.ListSolutionsAsync(env));
            if (solutions is null) return;
            _env = env;
            ResetTable();
            table.ItemsSource = null;
            solution.ItemsSource = new[] { Item<SolutionInfo?>(null, "(todas as tabelas)") }
                .Concat(solutions.Select(s => Item<SolutionInfo?>(s, s.Display))).ToList();
            solution.IsEnabled = true;
            solution.SelectedIndex = 0;
        };

        void FillTables()
        {
            var q = search.Text.Trim();
            table.ItemsSource = _tables.Where(t => q.Length == 0 || t.Display.Contains(q, StringComparison.CurrentCultureIgnoreCase))
                                       .Select(t => Item(t, t.Display)).ToList();
        }
        search.TextChanged += (_, _) => FillTables();

        solution.SelectionChanged += async (_, _) =>
        {
            if (solution.SelectedItem is not ComboBoxItem it) return;
            var sid = (it.Tag as SolutionInfo)?.Id;
            var env = _env;
            ResetTable();
            table.ItemsSource = null;
            var tables = await Busy("Carregando tabelas...", () => service.ListTablesAsync(env, sid));
            if (tables is null) return;
            _tables = tables;
            FillTables();
            table.IsEnabled = true;
            _status.Text = $"{tables.Count} tabela(s). Escolha a que quer alterar.";
        };

        table.SelectionChanged += async (_, _) =>
        {
            if ((table.SelectedItem as ComboBoxItem)?.Tag is not TableInfo t) { ResetTable(); return; }
            if (t == _table) return;
            ResetTable();
            var env = _env;
            var fields = await Busy($"Carregando campos de {t.Display}...", () => service.ListFieldsAsync(env, t.LogicalName));
            if (fields is null) { table.SelectedItem = null; return; }
            (_table, _fields) = (t, fields);
            _status.Text = $"{t.Display}: {fields.Count} campo(s). Monte o filtro e veja a prévia.";
        };

        var card = Card("1. Ambiente e tabela");
        var urlRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(connect, Dock.Right);
        urlRow.Children.Add(connect);
        urlRow.Children.Add(url);
        Add(card, ToolsUiFactory.Label("URL do ambiente"), urlRow,
                  ToolsUiFactory.Label("Solução"), Spaced(solution),
                  ToolsUiFactory.Label("Buscar tabela"), Spaced(search), table);
        return card;
    }

    // ── 2. Filtro ─────────────────────────────────────────────────────────────

    private Border FilterCard()
    {
        var add = ToolsUiFactory.ActionButton("+ Condição", AppTheme.Surface3);
        add.Click += (_, _) => { if (NeedTable()) _conditions.Children.Add(ConditionRow()); };
        var preview = ToolsUiFactory.ActionButton("Ver prévia", AppTheme.Primary);
        preview.Margin = new Thickness(8, 0, 0, 0);
        preview.Click += async (_, _) => await PreviewAsync();

        var card = Card("2. Quais registros");
        Add(card, Hint("Sem condições, pega todos os registros da tabela (até o limite)."), _conditions, _useFetch, _fetch,
            new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0), Children = { add, preview } });
        return card;
    }

    private UIElement ConditionRow()
    {
        var field = FieldCombo(_fields);
        var op = new ComboBox { ItemsSource = Operators.Select(o => Item(o.Op, o.Label)).ToList(), SelectedIndex = 0, Width = 130, Margin = new Thickness(0, 0, 6, 0) };
        var value = new ContentControl();
        field.SelectionChanged += (_, _) => value.Content = ValueInput(Selected<FieldInfo>(field));
        op.SelectionChanged += (_, _) => value.Visibility = Selected<string>(op) is "null" or "not-null" ? Visibility.Collapsed : Visibility.Visible;
        return EditorRow(_conditions, field, op, value);
    }

    /// <summary>Condições da tela; linha incompleta é erro (ignorá-la ampliaria o filtro).</summary>
    private List<Condition>? Conditions()
    {
        if (_useFetch.IsChecked == true) return [];
        var list = new List<Condition>();
        foreach (var r in _conditions.Children.OfType<FrameworkElement>().Select(e => (Row)e.Tag))
        {
            var f = Selected<FieldInfo>(r.Field);
            var op = Selected<string>(r.Op!) ?? "eq";
            var value = ValueText(r.Value);
            if (f is null || (op is not ("null" or "not-null") && value.Trim().Length == 0))
            {
                _status.Text = "✗ Há uma condição sem campo ou sem valor. Complete ou remova (✕) antes de continuar.";
                return null;
            }
            list.Add(new Condition(f.LogicalName, op, value, f.Type == "DateTime"));
        }
        return list;
    }

    // ── 3. Alteração ──────────────────────────────────────────────────────────

    private Border ChangeCard()
    {
        var add = ToolsUiFactory.ActionButton("+ Campo", AppTheme.Surface3);
        add.Click += (_, _) => { if (NeedTable()) _changes.Children.Add(ChangeRow()); };
        var apply = ToolsUiFactory.ActionButton("Aplicar alteração", AppTheme.Red);
        apply.Margin = new Thickness(8, 0, 0, 0);
        apply.Click += async (_, _) => await ApplyAsync();
        var restore = ToolsUiFactory.ActionButton("Restaurar backup", AppTheme.Surface3);
        restore.Margin = new Thickness(8, 0, 0, 0);
        restore.Click += async (_, _) => await RestoreAsync();

        var card = Card("3. O que alterar");
        Add(card, Hint("Deixe o valor vazio para limpar o campo. Antes de gravar, um arquivo de backup (JSON) com os valores atuais é salvo; ele serve para desfazer."),
            _changes,
            new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 10), Children = { add, apply, restore } },
            new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8), Children = { ToolsUiFactory.Label($"Limite por execução (máx. {BulkUpdateService.MaxRecords})"), _limit } },
            new StackPanel { Orientation = Orientation.Horizontal, Children = { ToolsUiFactory.Label($"Registros por lote (máx. {BulkUpdateService.MaxBatchSize})"), _batch } });
        return card;
    }

    private UIElement ChangeRow()
    {
        var field = FieldCombo(_fields.Where(f => f.CanUpdate));
        var value = new ContentControl();
        field.SelectionChanged += (_, _) => value.Content = ValueInput(Selected<FieldInfo>(field));
        return EditorRow(_changes, field, null, value);
    }

    // ── Ações ─────────────────────────────────────────────────────────────────

    private async Task PreviewAsync()
    {
        if (!NeedTable() || Limit() is not { } limit) return;
        if (Conditions() is not { } conditions) return;
        var cols = conditions.Select(c => c.Field)
            .Concat(_changes.Children.OfType<FrameworkElement>().Select(r => Selected<FieldInfo>(((Row)r.Tag).Field)?.LogicalName))
            .OfType<string>().Distinct().ToList();
        if (await Fetch(conditions, cols, limit) is not { } result) return;
        _grid.ItemsSource = PreviewTable(result.Records, cols).DefaultView;
        _status.Text = result.More
            ? $"⚠ Mais de {limit} registros. Refine o filtro (mostrando os primeiros {limit})."
            : $"{result.Records.Count} registro(s) seriam alterados{NoFilterNote(conditions)}.";
    }

    private async Task ApplyAsync()
    {
        if (!NeedTable() || Limit() is not { } limit) return;
        var table = _table!;
        var changes = _changes.Children.OfType<FrameworkElement>().Select(r => (Row)r.Tag)
            .Where(r => Selected<FieldInfo>(r.Field) is not null).ToList();
        if (changes.Count == 0) { _status.Text = "Adicione pelo menos um campo em \"3. O que alterar\"."; return; }

        var body = new JsonObject();
        try
        {
            foreach (var r in changes)
            {
                var f = Selected<FieldInfo>(r.Field)!;
                body[f.LogicalName] = BulkUpdateService.ToJson(f, ValueText(r.Value));
            }
        }
        catch (FormatException ex) { _status.Text = $"✗ {ex.Message}"; return; }

        // Status e razão do status andam juntos: o backup leva os dois para a volta ser exata.
        var backupCols = body.Select(p => p.Key).ToList();
        if (backupCols.Contains("statecode") || backupCols.Contains("statuscode"))
            backupCols = backupCols.Union(["statecode", "statuscode"]).ToList();

        if (Conditions() is not { } conditions) return;
        if (await Fetch(conditions, backupCols, limit) is not { } result) return;
        if (result.More) { _status.Text = $"✗ O filtro pega mais de {limit} registros. Refine o filtro antes de alterar."; return; }
        var records = result.Records;
        if (records.Count == 0) { _status.Text = "Nenhum registro atende ao filtro."; return; }

        var backup = new DataTable(table.LogicalName);
        backup.Columns.Add(table.PrimaryId);
        foreach (var c in backupCols) backup.Columns.Add(c);
        foreach (var rec in records)
            backup.Rows.Add(new[] { table.PrimaryId }.Concat(backupCols).Select(c => (object)BulkUpdateService.RawText(rec, c)).ToArray());

        // ETag da leitura: se o registro mudar até a confirmação, ele não é sobrescrito (412 no relatório).
        var updates = records.Select(r => (Guid.Parse(BulkUpdateService.RawText(r, table.PrimaryId)), (JsonObject)body.DeepClone(),
                                           BulkUpdateService.RawText(r, "@odata.etag") is { Length: > 0 } etag ? etag : "*")).ToList();
        await RunAsync(table, updates, backup, $"Alterar {updates.Count} registro(s) de {table.Display}{NoFilterNote(conditions)}?\n\n" +
                                               string.Join("\n", body.Select(p => $"• {p.Key} = {p.Value?.ToJsonString() ?? "(vazio)"}")));
    }

    private async Task RestoreAsync()
    {
        if (!NeedTable()) return;
        var table = _table!;
        if (ToolsUiFactory.PickOpenFile() is not { } path) return;
        var data = await Busy("Lendo backup...", () => Task.Run(() => TabularFile.Load(path)));
        if (data is null) return;
        if (data.Columns.Count < 2 || data.Columns[0].ColumnName != table.PrimaryId)
        {
            _status.Text = $"✗ Este arquivo não é um backup de {table.Display}: a primeira coluna deveria ser \"{table.PrimaryId}\".";
            return;
        }
        var cols = data.Columns.Cast<DataColumn>().Skip(1)
            .Select(c => (c.ColumnName, Field: _fields.FirstOrDefault(f => f.LogicalName == c.ColumnName && f.CanUpdate))).ToList();
        if (cols.FirstOrDefault(c => c.Field is null) is { ColumnName: { } bad } && bad.Length > 0)
        {
            _status.Text = $"✗ A coluna \"{bad}\" do backup não é um campo editável de {table.Display}.";
            return;
        }

        var updates = new List<(Guid, JsonObject, string)>();
        try
        {
            foreach (DataRow row in data.Rows)
            {
                var o = new JsonObject();
                foreach (var (name, field) in cols) o[name] = BulkUpdateService.ToJson(field!, row[name]?.ToString(), fromBackup: true);
                updates.Add((Guid.Parse(row[0].ToString()!), o, "*"));
            }
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException) { _status.Text = $"✗ Backup inválido: {ex.Message}"; return; }

        await RunAsync(table, updates, null, $"Restaurar {updates.Count} registro(s) de {table.Display} com os valores de {Path.GetFileName(path)}?");
    }

    /// <summary>Backup (se houver) → confirmação → envio em lotes → relatório de falhas.</summary>
    private async Task RunAsync(TableInfo table, List<(Guid Id, JsonObject Body, string ETag)> updates, DataTable? backup, string question)
    {
        if (!int.TryParse(_batch.Text, out var batchSize) || batchSize is < 1 or > BulkUpdateService.MaxBatchSize)
        {
            _status.Text = $"✗ Registros por lote precisa estar entre 1 e {BulkUpdateService.MaxBatchSize}.";
            return;
        }
        string? backupPath = null;
        if (backup is not null)
        {
            // JSON: guarda o texto inteiro (Excel corta células acima de 32 mil caracteres).
            backupPath = ToolsUiFactory.PickSaveFile($"backup_{table.LogicalName}_{DateTime.Now:yyyyMMdd_HHmm}.json", "JSON (*.json)|*.json");
            if (backupPath is null) { _status.Text = "Cancelado: o backup é obrigatório antes de alterar."; return; }
            var bp = backupPath;
            if (await Busy("Salvando backup...", () => Task.Run(() => { TabularFile.Save(backup, bp); return bp; })) is null) return;
        }
        if (!Confirm($"Ambiente: {_env}\n\n{question}", updates.Count)) { _status.Text = "Nada foi alterado."; return; }

        _cts = new CancellationTokenSource();
        _left.IsEnabled = false;
        _cancel.Visibility = _progress.Visibility = Visibility.Visible;
        _progress.Maximum = updates.Count;
        _progress.Value = 0;
        var progress = new Progress<(int Done, int Failed)>(p =>
        {
            _progress.Value = p.Done;
            _status.Text = $"Enviando... {p.Done} de {updates.Count} · falhas: {p.Failed}";
        });
        List<BulkFailure>? failures = null;
        try
        {
            var env = _env;
            failures = await Task.Run(() => service.UpdateAsync(env, table, updates, progress, _cts.Token, batchSize));
        }
        catch (OperationCanceledException) { _status.Text = "⏹ Cancelado. Os lotes já enviados foram gravados; use o backup para desfazer."; }
        catch (Exception ex)
        {
            Log.Warning(ex, "[BulkUpdate] Falha");
            _status.Text = $"✗ {ex.Message}";
        }
        finally
        {
            _left.IsEnabled = true;
            _cancel.Visibility = _progress.Visibility = Visibility.Collapsed;
            _cts.Dispose();
            _cts = null;
        }
        if (failures is null) return;

        var report = new DataTable("Falhas");
        report.Columns.Add(table.PrimaryId);
        report.Columns.Add("Erro");
        foreach (var f in failures) report.Rows.Add(f.Id.ToString(), f.Error);
        _grid.ItemsSource = report.DefaultView;
        var saved = backupPath is null ? "" : $" Backup: {backupPath}.";
        if (failures.Count > 0 && backupPath is not null)
        {
            var reportPath = Path.ChangeExtension(backupPath, null) + "_falhas.xlsx";
            try { TabularFile.Save(report, reportPath); saved += $" Falhas: {reportPath}."; }
            catch (Exception ex) { Log.Warning(ex, "[BulkUpdate] Relatório não salvo"); }
        }
        _status.Text = $"✓ {updates.Count - failures.Count} de {updates.Count} gravado(s), {failures.Count} com erro.{saved}";
    }

    // ── Apoio ─────────────────────────────────────────────────────────────────

    private string NoFilterNote(List<Condition> conditions) =>
        _useFetch.IsChecked != true && conditions.Count == 0 ? " (⚠ SEM FILTRO: todos os registros da tabela)" : "";

    private async Task<FetchResult?> Fetch(List<Condition> conditions, List<string> columns, int limit)
    {
        string xml;
        try { xml = BulkUpdateService.BuildFetch(_table!, conditions, _useFetch.IsChecked == true ? _fetch.Text : null, columns, limit); }
        catch (Exception ex) when (ex is ArgumentException or System.Xml.XmlException) { _status.Text = $"✗ {ex.Message}"; return null; }
        var (env, table) = (_env, _table!);
        return await Busy("Consultando registros...", () => service.FetchAsync(env, table, xml));
    }

    private DataTable PreviewTable(List<JsonElement> records, List<string> cols)
    {
        var t = new DataTable();
        var all = new[] { _table!.PrimaryName }.Concat(cols).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
        foreach (var c in all) t.Columns.Add(_fields.FirstOrDefault(f => f.LogicalName == c)?.Display ?? c);
        foreach (var r in records)
            t.Rows.Add(all.Select(c => (object)(DataverseReader.Formatted(r, c) is { Length: > 0 } fv ? fv : BulkUpdateService.RawText(r, c))).ToArray());
        return t;
    }

    /// <summary>Roda com o painel travado; erro vira texto no status e devolve null.</summary>
    private async Task<T?> Busy<T>(string text, Func<Task<T>> work) where T : class
    {
        _left.IsEnabled = false;
        _status.Text = text;
        try { return await work(); }
        catch (Exception ex)
        {
            Log.Warning(ex, "[BulkUpdate] Falha");
            _status.Text = $"✗ {ex.Message}";
            return null;
        }
        finally { _left.IsEnabled = true; }
    }

    /// <summary>Esquece tabela, campos, condições e prévia: nada do alvo anterior sobra na tela.</summary>
    private void ResetTable()
    {
        (_table, _fields) = (null, []);
        _conditions.Children.Clear();
        _changes.Children.Clear();
        _grid.ItemsSource = null;
    }

    private bool NeedTable()
    {
        if (_table is not null) return true;
        _status.Text = "Escolha a tabela em \"1. Ambiente e tabela\" primeiro.";
        return false;
    }

    private int? Limit()
    {
        if (int.TryParse(_limit.Text, out var n) && n is > 0 and <= BulkUpdateService.MaxRecords) return n;
        _status.Text = $"✗ O limite precisa estar entre 1 e {BulkUpdateService.MaxRecords}.";
        return null;
    }

    private static bool Confirm(string question, int count)
    {
        var input = ToolsUiFactory.InputBox();
        var ok = ToolsUiFactory.ActionButton("Confirmar", AppTheme.Red);
        ok.IsEnabled = false;
        var cancel = ToolsUiFactory.ActionButton("Voltar", AppTheme.Surface3);
        cancel.Margin = new Thickness(8, 0, 0, 0);
        input.TextChanged += (_, _) => ok.IsEnabled = input.Text.Trim() == count.ToString();
        var win = new Window
        {
            Title = "Confirmar edição em massa",
            Owner = Application.Current.MainWindow,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            Background = AppTheme.Brush(AppTheme.Surface),
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                MaxWidth = 460,
                Children =
                {
                    new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap, Foreground = AppTheme.Brush(AppTheme.Text), Margin = new Thickness(0, 0, 0, 14) },
                    new TextBlock { Text = $"Digite {count} para confirmar:", Foreground = AppTheme.Brush(AppTheme.TextSub), Margin = new Thickness(0, 0, 0, 6) },
                    input,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0), Children = { ok, cancel } },
                },
            },
        };
        ok.Click += (_, _) => win.DialogResult = true;
        cancel.Click += (_, _) => win.DialogResult = false;
        win.Loaded += (_, _) => input.Focus();
        return win.ShowDialog() == true;
    }

    private sealed record Row(ComboBox Field, ComboBox? Op, ContentControl Value);

    private static UIElement EditorRow(Panel owner, ComboBox field, ComboBox? op, ContentControl value)
    {
        var remove = ToolsUiFactory.ActionButton("✕", AppTheme.Surface3);
        remove.Margin = new Thickness(6, 0, 0, 0);
        var line = new DockPanel { Margin = new Thickness(0, 0, 0, 6), Tag = new Row(field, op, value) };
        DockPanel.SetDock(remove, Dock.Right);
        line.Children.Add(remove);
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        if (op is not null) { DockPanel.SetDock(op, Dock.Right); top.Children.Add(op); }
        top.Children.Add(field);
        line.Children.Add(new StackPanel { Children = { top, value } });
        remove.Click += (_, _) => owner.Children.Remove(line);
        return line;
    }

    private static ComboBox FieldCombo(IEnumerable<FieldInfo> fields) =>
        new() { ItemsSource = fields.Select(f => Item(f, $"{f.Display} · {f.Type}")).ToList(), Margin = new Thickness(0, 0, 6, 0) };

    private static FrameworkElement ValueInput(FieldInfo? f) =>
        f?.Options is { } opts
            ? new ComboBox { ItemsSource = opts.Select(o => Item(o.Value.ToString(), o.Display)).ToList() }
            : Tip(ToolsUiFactory.InputBox(), f?.Type == "DateTime" ? "dd/MM/aaaa" : f is not null && f.Type is "Lookup" or "Owner" or "Customer" ? "GUID do registro" : null);

    private static TextBox Tip(TextBox t, string? tip) { t.ToolTip = tip; return t; }

    private static string ValueText(ContentControl c) => c.Content switch
    {
        ComboBox cb => Selected<string>(cb) ?? "",
        TextBox tb => tb.Text,
        _ => "",
    };

    private static ComboBoxItem Item<T>(T tag, string text) => new() { Content = text, Tag = tag };

    private static T? Selected<T>(ComboBox c) where T : class => (c.SelectedItem as ComboBoxItem)?.Tag as T;

    private static Border Card(string title)
    {
        // "1. Ambiente e tabela" → círculo com o número + título.
        var (n, text) = (title[..title.IndexOf('.')], title[(title.IndexOf('.') + 1)..].Trim());
        var step = new Border
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Margin = new Thickness(0, 0, 10, 0),
            Background = AppTheme.AlphaBrush(AppTheme.Accent, 0x33),
            Child = new TextBlock { Text = n, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = AppTheme.Brush(AppTheme.Accent), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14), Children = { step, new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = AppTheme.Brush(AppTheme.Text), VerticalAlignment = VerticalAlignment.Center } } };
        var card = ModernUi.Panel(new StackPanel { Children = { head } }, 22);
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;
    }

    private static void Add(Border card, params UIElement[] items)
    {
        foreach (var i in items) ((StackPanel)card.Child).Children.Add(i);
    }

    private static FrameworkElement Spaced(FrameworkElement e)
    {
        e.Margin = new Thickness(0, 0, 0, 10);
        return e;
    }

    private static TextBlock Hint(string text) =>
        new() { Text = text, FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = AppTheme.Brush(AppTheme.TextMuted), Margin = new Thickness(0, 0, 0, 8) };
}
