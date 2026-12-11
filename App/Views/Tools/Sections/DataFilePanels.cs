// =============================================================================
//  DataFilePanels.cs — Ferramentas de arquivo: Duplicados, Comparar arquivos e
//  Conversor (JSON / Excel / CSV). Tudo local, nada vai para a rede.
//  Visual: arquivo na barra de comando, opções como campos, dados numa grade
//  arredondada com estado vazio.
// =============================================================================

using D365Assistant.Core.Services.Tools;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using System.Data;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections;

/// <summary>Peças comuns: abrir arquivo em segundo plano, status, grade e ações.</summary>
internal sealed class DataPanel
{
    public readonly DockPanel Root = new();
    public readonly TextBlock Status = ModernUi.Status();
    public readonly DataGrid Grid = ToolsUiFactory.DataGrid();
    public readonly WrapPanel Options = new() { Margin = new Thickness(6, 14, 0, 0) };
    public readonly StackPanel Actions = new() { Orientation = Orientation.Horizontal };
    private readonly Grid _body;

    public DataPanel(UIElement top, string hint, string emptyGlyph, string emptyText, UIElement? below = null)
    {
        Status.Text = hint;
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 18), Children = { top, Options } };
        if (below is not null) head.Children.Add(below);
        DockPanel.SetDock(head, Dock.Top); Root.Children.Add(head);
        var header = Header(Status, Actions);
        DockPanel.SetDock(header, Dock.Top); Root.Children.Add(header);
        _body = WithEmpty(TablePanel(Grid), EmptyState(emptyGlyph, emptyText), () => Grid.ItemsSource is null);
        Root.Children.Add(_body);
    }

    /// <summary>Barra de arquivo: nome em destaque, detalhe embaixo e botão de abrir.</summary>
    public static Border FileBar(string placeholder, out TextBlock name, out TextBlock detail, Button open)
    {
        name = new TextBlock { Text = placeholder, FontSize = 16, Foreground = AppTheme.Brush(AppTheme.Text), TextTrimming = TextTrimming.CharacterEllipsis };
        detail = Hint("JSON, Excel (.xlsx) ou CSV", 12);
        detail.Margin = new Thickness(0, 6, 0, 0);
        return CommandBar("", new StackPanel { Children = { name, detail } }, open);
    }

    public static void ShowFile(TextBlock name, TextBlock detail, string path, DataTable t)
    {
        name.Text = Path.GetFileName(path);
        name.ToolTip = path;
        detail.Text = $"{t.Rows.Count} linha(s) · {t.Columns.Count} coluna(s)";
    }

    /// <summary>Pede o arquivo e carrega fora da UI. Devolve null se cancelou ou falhou.</summary>
    public async Task<(DataTable Table, string Path)?> OpenAsync()
    {
        if (ToolsUiFactory.PickOpenFile() is not { } path) return null;
        Status.Text = $"Abrindo {Path.GetFileName(path)}...";
        try
        {
            var t = await Task.Run(() => TabularFile.Load(path));
            t.TableName = Path.GetFileNameWithoutExtension(path);
            return (t, path);
        }
        catch (Exception ex)
        {
            Status.Text = $"✗ Não consegui abrir {Path.GetFileName(path)}: {ex.Message}";
            return null;
        }
    }

    public void Show(DataTable t)
    {
        Grid.ItemsSource = t.DefaultView;
        Refresh(_body);
    }

    /// <summary>
    /// Roda o cálculo fora da UI (arquivos grandes travariam a janela) com o painel
    /// desabilitado. Erros viram texto no status. Devolve null se falhou.
    /// </summary>
    public async Task<T?> RunAsync<T>(string busy, Func<T> work) where T : class
    {
        Root.IsEnabled = false;
        Status.Text = busy;
        try { return await Task.Run(work); }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[Ferramentas de arquivo] Falha");
            Status.Text = $"✗ {ex.Message}";
            return null;
        }
        finally { Root.IsEnabled = true; }
    }

    /// <summary>Igual ao RunAsync, para chamadas à rede (já assíncronas).</summary>
    public async Task<T?> RunTaskAsync<T>(string busy, Func<Task<T>> work) where T : class
    {
        Root.IsEnabled = false;
        Status.Text = busy;
        try { return await work(); }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[Ferramentas de dados] Falha");
            Status.Text = $"✗ {ex.Message}";
            return null;
        }
        finally { Root.IsEnabled = true; }
    }

    /// <summary>Pergunta onde salvar e grava fora da UI; build monta a tabela (pode ser pesado).</summary>
    public async Task ExportAsync(string name, Func<DataTable?> build)
    {
        if (ToolsUiFactory.PickSaveFile($"{name}_{DateTime.Now:yyyyMMdd_HHmm}.xlsx") is not { } path) return;
        var saved = await RunAsync("Salvando...", () =>
        {
            var t = build();
            if (t is null || t.Rows.Count == 0) return "Nada para exportar.";
            TabularFile.Save(t, path);
            return $"✓ Exportado: {path}";
        });
        if (saved is not null) Status.Text = saved;
    }

    public void Action(Button b)
    {
        if (Actions.Children.Count > 0) b.Margin = new Thickness(8, 0, 0, 0);
        Actions.Children.Add(b);
    }

    public void Option(string label, UIElement control)
    {
        var f = Field(label, control, 0);
        f.Margin = new Thickness(0, 0, 16, 0);
        Options.Children.Add(f);
    }

    public static ComboBox Combo(double width = 240) => new() { Width = width };
}

public static class DuplicatesPanel
{
    public static UIElement Build()
    {
        var open = Primary("Abrir arquivo");
        var bar = DataPanel.FileBar("Abra um arquivo com os registros", out var name, out var detail, open);
        var p = new DataPanel(bar, "Abra um arquivo, escolha o campo-chave (ex.: e-mail) e veja as linhas repetidas.",
            "", "As linhas do arquivo e os duplicados aparecem aqui.");
        DataTable? data = null, dups = null;
        var key = DataPanel.Combo();
        var key2 = DataPanel.Combo(200);
        var date = DataPanel.Combo();
        var loose = new CheckBox { Content = "Ignorar pontuação, espaços e acentos", VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 16, 10), ToolTip = "\"11.111.111/0001-11\" = \"11111111000111\" e \"São\" = \"Sao\"" };

        open.Click += async (_, _) =>
        {
            if (await p.OpenAsync() is not var (t, path)) return;
            data = t;
            var cols = t.Columns.Cast<DataColumn>().Select(c => c.ColumnName).ToList();
            key.ItemsSource = cols;
            key.SelectedItem = cols.FirstOrDefault(c => c.Contains("mail", StringComparison.OrdinalIgnoreCase)) ?? cols.FirstOrDefault();
            date.ItemsSource = new[] { "(manter a primeira)" }.Concat(cols).ToList();
            date.SelectedIndex = 0;
            key2.ItemsSource = new[] { "(nenhuma)" }.Concat(cols).ToList();
            key2.SelectedIndex = 0;
            DataPanel.ShowFile(name, detail, path, t);
            p.Show(t);
            p.Status.Text = "Escolha o campo-chave e clique em Ver duplicados.";
        };

        string? DateColumn() => date.SelectedIndex > 0 ? date.SelectedItem as string : null;
        string[] Keys(string k) => key2.SelectedIndex > 0 && key2.SelectedItem is string k2 && k2 != k ? [k, k2] : [k];

        var find = Primary("Ver duplicados");
        find.Click += async (_, _) =>
        {
            if (data is null || key.SelectedItem is not string k) { p.Status.Text = "Abra um arquivo primeiro."; return; }
            var (d, keys, l) = (data, Keys(k), loose.IsChecked == true);
            if (await p.RunAsync("Procurando duplicados...", () => DataTools.FindDuplicates(d, keys, l)) is not { } found) return;
            dups = found;
            p.Show(dups);
            var what = string.Join(" + ", keys);
            p.Status.Text = dups.Rows.Count == 0
                ? $"Nenhum valor repetido em \"{what}\"."
                : $"{DataTools.GroupCount(dups)} valor(es) de \"{what}\" repetido(s), em {dups.Rows.Count} linha(s).";
        };
        find.VerticalAlignment = VerticalAlignment.Bottom;

        var exportDups = Secondary("Exportar duplicados", "");
        exportDups.Click += async (_, _) => await p.ExportAsync("duplicados", () => dups);

        var exportClean = Secondary("Exportar sem duplicados", "");
        exportClean.Click += async (_, _) =>
        {
            if (data is null || key.SelectedItem is not string k) { p.Status.Text = "Abra um arquivo primeiro."; return; }
            var (d, keys, l, dc) = (data, Keys(k), loose.IsChecked == true, DateColumn());
            await p.ExportAsync("sem_duplicados", () => DataTools.RemoveDuplicates(d, keys, l, dc));
        };

        p.Option("Campo-chave", key);
        p.Option("E também (opcional)", key2);
        p.Option("Manter a mais recente por", date);
        p.Options.Children.Add(loose);
        p.Options.Children.Add(find);
        p.Action(exportDups);
        p.Action(exportClean);
        return p.Root;
    }
}

public static class CompareFilesPanel
{
    public static UIElement Build()
    {
        var openA = Primary("Abrir A");
        var openB = Primary("Abrir B");
        var barA = DataPanel.FileBar("Arquivo A", out var nameA, out var detailA, openA);
        var barB = DataPanel.FileBar("Arquivo B", out var nameB, out var detailB, openB);
        var bars = new Grid();
        bars.ColumnDefinitions.Add(new ColumnDefinition());
        bars.ColumnDefinitions.Add(new ColumnDefinition());
        barB.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(barB, 1);
        bars.Children.Add(barA);
        bars.Children.Add(barB);

        var p = new DataPanel(bars, "Abra o arquivo A e o B (JSON, Excel ou CSV). Linhas iguais não aparecem no resultado.",
            "", "Abra os dois arquivos e compare pelo campo-chave.");
        DataTable? a = null, b = null, result = null;
        var key = DataPanel.Combo();

        void RefreshKeys()
        {
            if (a is null || b is null) return;
            var common = a.Columns.Cast<DataColumn>().Select(c => c.ColumnName).Where(b.Columns.Contains).ToList();
            key.ItemsSource = common;
            key.SelectedItem = common.FirstOrDefault(c => c.Contains("id", StringComparison.OrdinalIgnoreCase)) ?? common.FirstOrDefault();
            p.Status.Text = common.Count == 0 ? "✗ Os arquivos não têm nenhuma coluna em comum." : "Escolha a chave e clique em Comparar.";
        }

        openA.Click += async (_, _) =>
        {
            if (await p.OpenAsync() is not var (t, path)) return;
            a = t; DataPanel.ShowFile(nameA, detailA, path, t);
            p.Show(t); RefreshKeys();
        };
        openB.Click += async (_, _) =>
        {
            if (await p.OpenAsync() is not var (t, path)) return;
            b = t; DataPanel.ShowFile(nameB, detailB, path, t);
            p.Show(t); RefreshKeys();
        };

        var compare = Primary("Comparar");
        compare.VerticalAlignment = VerticalAlignment.Bottom;
        compare.Click += async (_, _) =>
        {
            if (a is null || b is null || key.SelectedItem is not string k) { p.Status.Text = "Abra os dois arquivos primeiro."; return; }
            var (ta, tb) = (a, b);
            if (await p.RunAsync("Comparando...", () => DataTools.Compare(ta, tb, k)) is not { } cmp) return;
            result = cmp;
            p.Show(result);
            int Count(string s) => cmp.Rows.Cast<DataRow>().Count(r => (string)r["Situação"] == s);
            p.Status.Text = $"Só em A: {Count("Só em A")} · Só em B: {Count("Só em B")} · Diferentes: {Count("Diferente")} · Sem chave: {Count("Sem chave em A") + Count("Sem chave em B")}";
        };
        var export = Secondary("Exportar", "");
        export.Click += async (_, _) => await p.ExportAsync("comparacao", () => result);

        p.Option("Campo-chave", key);
        p.Options.Children.Add(compare);
        p.Action(export);
        return p.Root;
    }
}

public static class ConverterPanel
{
    public static UIElement Build()
    {
        var open = Primary("Abrir arquivo");
        var bar = DataPanel.FileBar("Abra um arquivo para converter", out var name, out var detail, open);
        var p = new DataPanel(bar, "Abra um arquivo para ver os dados e o resumo das colunas; depois salve no formato que quiser.",
            "", "Os dados do arquivo aparecem aqui.");
        DataTable? data = null, summary = null;

        var view = ChipGroup(["Dados", "Resumo das colunas"], 0, async i =>
        {
            if (data is null) { p.Status.Text = "Abra um arquivo primeiro."; return; }
            if (i == 0) { p.Show(data); p.Status.Text = "Mostrando os dados."; return; }
            var d = data;
            summary ??= await p.RunAsync("Calculando...", () => DataTools.Summary(d));
            if (summary is null) return;
            p.Show(summary);
            p.Status.Text = "Preenchidos, vazios e valores distintos por coluna.";
        });
        view.VerticalAlignment = VerticalAlignment.Center;

        open.Click += async (_, _) =>
        {
            if (await p.OpenAsync() is not var (t, path)) return;
            data = t;
            summary = null;
            foreach (System.Windows.Controls.Primitives.ToggleButton c in view.Children) c.IsChecked = c == view.Children[0];
            DataPanel.ShowFile(name, detail, path, t);
            p.Show(t);
            p.Status.Text = "Mostrando os dados.";
        };

        var save = Primary("Salvar como...");
        save.Click += async (_, _) => await p.ExportAsync(data?.TableName ?? "dados", () => data);

        p.Options.Children.Add(view);
        p.Action(save);
        return p.Root;
    }
}
