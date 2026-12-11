// =============================================================================
//  CustomizationPanels.cs — Telas "Ribbon e comandos" e "Views em massa".
//  Ambiente pelo campo com o Cofre (AlmUi); toda gravação pede confirmação e
//  termina publicando a tabela.
// =============================================================================

using D365Assistant.Core.Services.Tools;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Sections.Viewer;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections;

public sealed class CustomizationPanels(CustomizationService svc, AlmUi alm)
{
    private static Border Editor(out Func<string> getText, out Action<string> setText)
    {
        var host = new Border { CornerRadius = new CornerRadius(12), ClipToBounds = true };
        RichTextBox? rtb = null;
        setText = text => host.Child = rtb = SyntaxHighlighter.MakeEditable(SyntaxHighlighter.Build(text, ContentLanguage.Html));
        getText = () => rtb is null ? "" : SyntaxHighlighter.GetText(rtb);
        setText("");
        return host;
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  Ribbon e comandos
    // ══════════════════════════════════════════════════════════════════════════

    public UIElement RibbonPanel()
    {
        var commands = new ObservableCollection<RibbonCommand>();
        var status = Status(text: "Informe o ambiente e a tabela (nome lógico) e carregue o ribbon.");
        RibbonDocument? doc = null;
        string url = "";
        DockPanel root = null!;

        TextBox envBox = null!;
        var editor = Editor(out var getText, out var setText);
        var table = Borderless(null, "Tabela, ex.: account", 12.5);
        async Task Load() => await AlmUi.RunAsync(root, status, "Carregando o ribbon...", async p =>
        {
            url = envBox.Text;
            var t = table.Text;
            doc = await Task.Run(() => svc.LoadRibbonAsync(url, t, p));
            commands.Clear();
            foreach (var c in doc.Commands) commands.Add(c);
            setText(doc.DiffXml);
            return $"{doc.Commands.Count} comando(s) em {doc.Table}, {doc.Commands.Count(c => c.Custom)} customizado(s).";
        });
        var env = alm.EnvField("Ambiente, ex.: DEV", out envBox, onEnter: () => _ = Load());
        table.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) _ = Load(); };
        var go = RoundButton("", "Carregar (Enter)");
        go.Click += async (_, _) => await Load();

        var save = Primary("Salvar e publicar");
        save.Click += async (_, _) =>
        {
            if (doc is null) { status.Text = "Carregue o ribbon primeiro."; return; }
            var xml = getText();
            if (MessageBox.Show($"Gravar o RibbonDiffXml de {doc.Table} em {alm.Label(url)} e publicar?\n\n{url}\n\n" +
                                "Vai por uma solução temporária (importada e apagada em seguida). Não dá para desfazer por aqui; " +
                                "o XML carregado continua no editor até você recarregar.",
                    "Salvar ribbon", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            var d = doc;
            await AlmUi.RunAsync(root, status, "Gravando o ribbon...", async p =>
            {
                await Task.Run(() => svc.SaveRibbonAsync(url, d, xml, p));
                return $"✓ Ribbon de {d.Table} publicado em {alm.Label(url)}. Recarregue para ver os comandos atualizados.";
            });
        };

        var list = CardList(CardTemplate(nameof(RibbonCommand.Id), nameof(RibbonCommand.Origin), sub: nameof(RibbonCommand.Rules),
            badgeColors: [("Customizado", AppTheme.Blue), ("Padrão", AppTheme.Gray)], monoSub: true, badgeWidth: 90), commands);
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is RibbonCommand c)
                status.Text = $"{c.Id}  ·  ações: {(c.Actions.Length > 0 ? c.Actions : "—")}";
        };

        var editorTitle = Hint("RibbonDiffXml (o que a tabela customiza). Regras ficam em <RuleDefinitions>.", 12);
        editorTitle.Margin = new Thickness(2, 0, 0, 8);
        var right = AlmUi.Titled(editorTitle, editor);
        var left = AlmUi.Titled(Header(status, save),
            WithEmpty(list, EmptyState("", "Os comandos da tabela aparecem aqui com as regras de habilitação e exibição, inclusive os padrão."),
                () => commands.Count == 0, commands));

        root = Page(null, Split(left, right, 380, 0.45),
            CommandBar("", new StackPanel { Children = { env, SubField("", table) } }, go));
        return root;
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  Views em massa
    // ══════════════════════════════════════════════════════════════════════════

    public UIElement ViewsPanel()
    {
        var views = new ObservableCollection<SavedView>();
        var status = Status(text: "Informe o ambiente e a tabela e liste as views.");
        string url = "", tableName = "";
        DockPanel root = null!;

        TextBox envBox = null!;
        var table = Borderless(null, "Tabela, ex.: account", 12.5);
        async Task Load() => await AlmUi.RunAsync(root, status, "Listando views...", async _ =>
        {
            (url, tableName) = (envBox.Text, table.Text.Trim());
            var list = await Task.Run(() => svc.ListViewsAsync(url, tableName));
            views.Clear();
            foreach (var v in list) views.Add(v);
            return $"{list.Count} view(s) de {tableName}. Selecione com Ctrl/Shift.";
        });
        var env = alm.EnvField("Ambiente, ex.: DEV", out envBox, onEnter: () => _ = Load());
        table.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) _ = Load(); };
        var go = RoundButton("", "Listar views (Enter)");
        go.Click += async (_, _) => await Load();

        var list = CardList(CardTemplate(nameof(SavedView.Name), nameof(SavedView.Kind), badgeWidth: 120), views);
        list.SelectionMode = SelectionMode.Extended;

        var column = new TextBox { Width = 220 };
        var width = new TextBox { Width = 70, Text = "150" };
        var all = Secondary("Selecionar todas");
        all.Click += (_, _) => list.SelectAll();
        var apply = Primary("Adicionar e publicar");
        apply.Click += async (_, _) =>
        {
            var chosen = list.SelectedItems.Cast<SavedView>().ToList();
            var col = column.Text.Trim().ToLowerInvariant();
            if (chosen.Count == 0) { status.Text = "Selecione as views na lista."; return; }
            if (col.Length == 0 || col.Contains('.')) { status.Text = "Informe o nome lógico de uma coluna da própria tabela."; return; }
            if (!int.TryParse(width.Text, out var w) || w is < 25 or > 1000) { status.Text = "Largura entre 25 e 1000."; return; }
            if (MessageBox.Show($"Adicionar a coluna {col} em {chosen.Count} view(s) de {tableName} em {alm.Label(url)} e publicar?\n\n{url}\n\n" +
                                string.Join("\n", chosen.Take(15).Select(v => "• " + v.Name)) + (chosen.Count > 15 ? "\n..." : ""),
                    "Views em massa", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            await AlmUi.RunAsync(root, status, "Gravando...", async p =>
            {
                var (updated, skipped, errors) = await Task.Run(() => svc.AddColumnToViewsAsync(url, tableName, chosen, col, w, p));
                if (errors.Count > 0)
                    MessageBox.Show(string.Join("\n", errors), "Views que falharam", MessageBoxButton.OK, MessageBoxImage.Warning);
                await Load();
                return $"✓ {updated} view(s) atualizada(s) e publicada(s), {skipped} já tinham a coluna, {errors.Count} erro(s).";
            });
        };

        var form = new StackPanel
        {
            Children =
            {
                Title("Adicionar coluna"),
                Field("Coluna (nome lógico)", column),
                Field("Largura (px)", width),
                Row(8, all, apply),
                Hint("A coluna entra no fim do grid e no select da consulta. Views que já têm a coluna são puladas; " +
                     "views gerenciadas não personalizáveis aparecem como erro.", 11.5),
            },
        };
        var left = AlmUi.Titled(Header(status),
            WithEmpty(list, EmptyState("", "As views ativas da tabela aparecem aqui."), () => views.Count == 0, views));
        root = Page(null, Split(left, Panel(form), 300, 0.6),
            CommandBar("", new StackPanel { Children = { env, SubField("", table) } }, go));
        return root;
    }
}
