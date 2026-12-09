// =============================================================================
//  DataFilePanels.cs — Ferramentas de arquivo: Duplicados, Comparar arquivos e
//  Conversor (JSON / Excel / CSV). Tudo local, nada vai para a rede.
// =============================================================================

using D365Assistant.Core.Services.Tools;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using System.Data;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace D365Assistant.Views.Tools.Sections;

/// <summary>Peças comuns: abrir arquivo em segundo plano, linha de status, grade.</summary>
internal sealed class DataPanel
{
    public readonly DockPanel Root = new();
    public readonly TextBlock Status = new() { FontSize = 12, Foreground = AppTheme.Brush(AppTheme.TextSub), Margin = new Thickness(2, 0, 0, 10), TextWrapping = TextWrapping.Wrap };
    public readonly DataGrid Grid = ToolsUiFactory.DataGrid();
    public readonly StackPanel Form = new();

    public DataPanel(string title, string hint)
    {
        Status.Text = hint;
        var card = ToolsUiFactory.Card(new Thickness(0, 0, 0, 12));
        Form.Children.Add(ToolsUiFactory.CardTitle(title));
        card.Child = Form;
        DockPanel.SetDock(card, Dock.Top); Root.Children.Add(card);
        DockPanel.SetDock(Status, Dock.Top); Root.Children.Add(Status);
        Root.Children.Add(Grid);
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

    public void Show(DataTable t) => Grid.ItemsSource = t.DefaultView;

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

    public static Button Btn(string text, bool primary = false, double left = 8)
    {
        var b = ToolsUiFactory.ActionButton(text, primary ? AppTheme.Primary : AppTheme.Surface3);
        b.Margin = new Thickness(left, 0, 0, 0);
        return b;
    }

    public static ComboBox Combo(double width = 220) => new() { Width = width, Margin = new Thickness(0, 0, 12, 0) };

    /// <summary>Linha horizontal "rótulo controle rótulo controle ...".</summary>
    public static WrapPanel Row(params UIElement[] items)
    {
        var p = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var i in items)
        {
            if (i is FrameworkElement fe && fe.Margin == default) fe.Margin = new Thickness(0, 0, 8, 0);
            p.Children.Add(i);
        }
        return p;
    }

    public static TextBlock Label(string text) => ToolsUiFactory.Label(text);
}

public static class DuplicatesPanel
{
    public static UIElement Build()
    {
        var p = new DataPanel("Duplicados em JSON, Excel ou CSV",
            "Abra um arquivo, escolha o campo-chave (ex.: e-mail) e veja as linhas repetidas.");
        DataTable? data = null, dups = null;
        var key = DataPanel.Combo();
        var date = DataPanel.Combo();
        var file = new TextBlock { Foreground = AppTheme.Brush(AppTheme.TextSub), VerticalAlignment = VerticalAlignment.Center, Text = "Nenhum arquivo" };

        var open = DataPanel.Btn("Abrir arquivo", left: 0);
        open.Click += async (_, _) =>
        {
            if (await p.OpenAsync() is not var (t, path)) return;
            data = t;
            var cols = t.Columns.Cast<DataColumn>().Select(c => c.ColumnName).ToList();
            key.ItemsSource = cols;
            key.SelectedItem = cols.FirstOrDefault(c => c.Contains("mail", StringComparison.OrdinalIgnoreCase)) ?? cols.FirstOrDefault();
            date.ItemsSource = new[] { "(manter a primeira)" }.Concat(cols).ToList();
            date.SelectedIndex = 0;
            file.Text = $"{Path.GetFileName(path)} · {t.Rows.Count} linha(s)";
            p.Show(t);
            p.Status.Text = "Escolha o campo-chave e clique em Ver duplicados.";
        };

        string? DateColumn() => date.SelectedIndex > 0 ? date.SelectedItem as string : null;

        var find = DataPanel.Btn("Ver duplicados", primary: true);
        find.Click += async (_, _) =>
        {
            if (data is null || key.SelectedItem is not string k) { p.Status.Text = "Abra um arquivo primeiro."; return; }
            var d = data;
            if (await p.RunAsync("Procurando duplicados...", () => DataTools.FindDuplicates(d, k)) is not { } found) return;
            dups = found;
            p.Show(dups);
            var groups = dups.Rows.Cast<DataRow>().Select(r => r[k]?.ToString()?.Trim().ToLowerInvariant()).Distinct().Count();
            p.Status.Text = dups.Rows.Count == 0
                ? $"Nenhum valor repetido em \"{k}\"."
                : $"{groups} valor(es) de \"{k}\" repetido(s), em {dups.Rows.Count} linha(s).";
        };

        var exportDups = DataPanel.Btn("⬇  Exportar duplicados");
        exportDups.Click += async (_, _) => await p.ExportAsync("duplicados", () => dups);

        var exportClean = DataPanel.Btn("⬇  Exportar sem duplicados");
        exportClean.Click += async (_, _) =>
        {
            if (data is null || key.SelectedItem is not string k) { p.Status.Text = "Abra um arquivo primeiro."; return; }
            var (d, dc) = (data, DateColumn());
            await p.ExportAsync("sem_duplicados", () => DataTools.RemoveDuplicates(d, k, dc));
        };

        p.Form.Children.Add(DataPanel.Row(open, file));
        p.Form.Children.Add(DataPanel.Row(DataPanel.Label("Campo-chave"), key, DataPanel.Label("Manter a mais recente por"), date));
        p.Form.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { find, exportDups, exportClean } });
        find.Margin = new Thickness(0);
        return p.Root;
    }
}

public static class CompareFilesPanel
{
    public static UIElement Build()
    {
        var p = new DataPanel("Comparar dois arquivos pelo campo-chave",
            "Abra o arquivo A e o B (JSON, Excel ou CSV). Linhas iguais não aparecem no resultado.");
        DataTable? a = null, b = null, result = null;
        var key = DataPanel.Combo();
        var fileA = new TextBlock { Foreground = AppTheme.Brush(AppTheme.TextSub), VerticalAlignment = VerticalAlignment.Center, Text = "—", Width = 260, TextTrimming = TextTrimming.CharacterEllipsis };
        var fileB = new TextBlock { Foreground = AppTheme.Brush(AppTheme.TextSub), VerticalAlignment = VerticalAlignment.Center, Text = "—", Width = 260, TextTrimming = TextTrimming.CharacterEllipsis };

        void RefreshKeys()
        {
            if (a is null || b is null) return;
            var common = a.Columns.Cast<DataColumn>().Select(c => c.ColumnName).Where(b.Columns.Contains).ToList();
            key.ItemsSource = common;
            key.SelectedItem = common.FirstOrDefault(c => c.Contains("id", StringComparison.OrdinalIgnoreCase)) ?? common.FirstOrDefault();
            p.Status.Text = common.Count == 0 ? "✗ Os arquivos não têm nenhuma coluna em comum." : "Escolha a chave e clique em Comparar.";
        }

        var openA = DataPanel.Btn("Arquivo A", left: 0);
        openA.Click += async (_, _) =>
        {
            if (await p.OpenAsync() is not var (t, path)) return;
            a = t; fileA.Text = $"{Path.GetFileName(path)} · {t.Rows.Count} linha(s)"; fileA.ToolTip = path;
            p.Show(t); RefreshKeys();
        };
        var openB = DataPanel.Btn("Arquivo B", left: 0);
        openB.Click += async (_, _) =>
        {
            if (await p.OpenAsync() is not var (t, path)) return;
            b = t; fileB.Text = $"{Path.GetFileName(path)} · {t.Rows.Count} linha(s)"; fileB.ToolTip = path;
            p.Show(t); RefreshKeys();
        };

        var compare = DataPanel.Btn("Comparar", primary: true, left: 0);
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
        var export = DataPanel.Btn("⬇  Exportar");
        export.Click += async (_, _) => await p.ExportAsync("comparacao", () => result);

        p.Form.Children.Add(DataPanel.Row(openA, fileA, openB, fileB));
        p.Form.Children.Add(DataPanel.Row(DataPanel.Label("Campo-chave"), key, compare, export));
        return p.Root;
    }
}

public static class ConverterPanel
{
    public static UIElement Build()
    {
        var p = new DataPanel("Conversor JSON / Excel / CSV",
            "Abra um arquivo para ver os dados e o resumo das colunas; depois salve no formato que quiser.");
        DataTable? data = null;
        var file = new TextBlock { Foreground = AppTheme.Brush(AppTheme.TextSub), VerticalAlignment = VerticalAlignment.Center, Text = "Nenhum arquivo" };

        var open = DataPanel.Btn("Abrir arquivo", left: 0);
        var showData = DataPanel.Btn("Dados");
        var showSummary = DataPanel.Btn("Resumo das colunas");
        var save = DataPanel.Btn("Salvar como...", primary: true);

        open.Click += async (_, _) =>
        {
            if (await p.OpenAsync() is not var (t, path)) return;
            data = t;
            file.Text = $"{Path.GetFileName(path)} · {t.Rows.Count} linha(s) · {t.Columns.Count} coluna(s)";
            p.Show(t);
            p.Status.Text = "Mostrando os dados.";
        };
        showData.Click += (_, _) => { if (data is not null) { p.Show(data); p.Status.Text = "Mostrando os dados."; } };
        showSummary.Click += async (_, _) =>
        {
            if (data is null) { p.Status.Text = "Abra um arquivo primeiro."; return; }
            var d = data;
            if (await p.RunAsync("Calculando...", () => DataTools.Summary(d)) is not { } summary) return;
            p.Show(summary);
            p.Status.Text = "Preenchidos, vazios e valores distintos por coluna.";
        };
        save.Click += async (_, _) => await p.ExportAsync(data?.TableName ?? "dados", () => data);

        p.Form.Children.Add(DataPanel.Row(open, file));
        p.Form.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { save, showData, showSummary } });
        save.Margin = new Thickness(0);
        return p.Root;
    }
}
