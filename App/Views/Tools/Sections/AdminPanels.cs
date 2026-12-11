// =============================================================================
//  AdminPanels.cs — Telas de administração entre ambientes:
//  Copiar configuração (registros DEV → PRD com o mesmo GUID), Usuários em lote
//  (roles, equipes, BU, desativar) e Modelos de email e Word (ver e copiar).
//  Ambiente digitado ou escolhido no Cofre, como nas telas de ALM.
// =============================================================================

using D365Assistant.Core.Services.Tools;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Components;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections;

public sealed class AdminUi(AlmUi alm, ConfigCopyService copy, UserBulkService users, TemplateService templates)
{
    private static readonly (string, System.Windows.Media.Color)[] CopyColors =
        [("Novo", AppTheme.Blue), ("Diferente", AppTheme.Yellow), ("Igual", AppTheme.Gray)];

    private bool Confirm(string text, string title) =>
        MessageBox.Show(text, title, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    private static TextBox ErrorBox() => new()
    {
        IsReadOnly = true,
        TextWrapping = TextWrapping.Wrap,
        FontSize = 11.5,
        Background = AppTheme.Brush(AppTheme.Bg),
        Foreground = AppTheme.Brush(AppTheme.Red),
        BorderThickness = new Thickness(0),
        MaxHeight = 160,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Margin = new Thickness(0, 10, 0, 0),
    };

    // ══════════════════════════════════════════════════════════════════════════
    //  Copiar configuração
    // ══════════════════════════════════════════════════════════════════════════

    public UIElement ConfigCopyPanel()
    {
        var rows = new ObservableCollection<CopyRow>();
        var status = Status(text: "Escolha origem, destino e a tabela; depois compare.");
        var detail = new DetailPane("Escolha um registro para ver o que vai ser gravado no destino.");
        CopyTable? table = null;
        string src = "", dst = "";
        DockPanel root = null!;

        TextBox srcBox = null!, dstBox = null!;
        var tableBox = Borderless(null, "Tabela (nome lógico), ex.: queue", 13);
        var filterBox = Borderless(null, "Filtro OData opcional, ex.: statecode eq 0", 13);

        async Task Compare() => await AlmUi.RunAsync(root, status, "Comparando...", async p =>
        {
            (src, dst) = (srcBox.Text.Trim(), dstBox.Text.Trim());
            if (src.Length == 0 || dst.Length == 0) return "Informe a origem e o destino.";
            if (src.TrimEnd('/').Equals(dst.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)) return "Origem e destino são o mesmo ambiente.";
            if (tableBox.Text.Trim().Length == 0) return "Informe a tabela (ou escolha um atalho).";
            var (s, d, name, filter) = (src, dst, tableBox.Text, filterBox.Text);
            table = await Task.Run(() => copy.GetTableAsync(s, name));
            var t = table;
            var list = await Task.Run(() => copy.CompareAsync(s, d, t, filter, p));
            rows.Clear();
            foreach (var r in list) rows.Add(r);
            detail.Clear();
            return $"{alm.Label(src)} → {alm.Label(dst)} · {t.LogicalName}: {N("Novo")} novo(s), {N("Diferente")} diferente(s), {N("Igual")} igual(is).";
        });
        int N(string s) => rows.Count(r => r.Status == s);

        var srcField = alm.EnvField("Origem, ex.: DEV", out srcBox, onEnter: () => _ = Compare());
        var dstField = alm.EnvField("Destino, ex.: PRD", out dstBox, 12.5, () => _ = Compare());
        dstField.Margin = new Thickness(0, 8, 0, 0);
        var go = RoundButton("", "Comparar (Enter)");
        go.Click += async (_, _) => await Compare();

        var presets = ChipGroup(ConfigCopyService.Presets.Select(p => p.Label).ToList(), -1, i =>
        {
            tableBox.Text = ConfigCopyService.Presets[i].Table;
            filterBox.Text = ConfigCopyService.Presets[i].Filter;
        });
        var tableBar = Panel(new StackPanel { Children = { tableBox, SubField("", filterBox) } }, 10);
        tableBar.Margin = new Thickness(0, 10, 0, 8);

        var view = CollectionViewSource.GetDefaultView(rows);
        var onlyDiff = true;
        view.Filter = o => !onlyDiff || ((CopyRow)o).Status != "Igual";
        var list = CardList(CardTemplate(nameof(CopyRow.Name), nameof(CopyRow.Status), sub: nameof(CopyRow.Detail), badgeColors: CopyColors, badgeWidth: 80), view);
        list.SelectionMode = SelectionMode.Extended;
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not CopyRow r || table is null) return;
            var body = ConfigCopyService.Payload(table, r.Source, r.Status == "Novo");
            var verb = r.Status switch { "Novo" => "POST (cria com o mesmo GUID)", "Diferente" => "PATCH", _ => "nada a gravar" };
            detail.Show(r.Name, $"{r.Status} · {verb}\n{r.Detail}", body.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        };

        var errors = ErrorBox();
        var run = Primary("Copiar para o destino");
        run.ToolTip = "Grava os selecionados; sem seleção, todos os novos e diferentes";
        run.Click += async (_, _) =>
        {
            if (table is null) { status.Text = "Compare primeiro."; return; }
            var sel = list.SelectedItems.Cast<CopyRow>().Where(r => r.Status != "Igual").ToList();
            if (sel.Count == 0) sel = rows.Where(r => r.Status != "Igual").ToList();
            if (sel.Count == 0) { status.Text = "Nada para copiar: está tudo igual."; return; }
            var (novos, difs) = (sel.Count(r => r.Status == "Novo"), sel.Count(r => r.Status == "Diferente"));
            if (!Confirm($"Gravar {sel.Count} registro(s) de {table.LogicalName} em {alm.Label(dst)}?\n\n{novos} novo(s) e {difs} atualização(ões).\n{dst}\n\nNão dá para desfazer por aqui.",
                    "Copiar configuração")) return;
            var (t, d) = (table, dst);
            string msg = "";
            await AlmUi.RunAsync(root, status, "Gravando...", async p =>
            {
                var res = await Task.Run(() => copy.CopyAsync(d, t, sel, p));
                errors.Text = string.Join("\n", res.Errors);
                return msg = $"✓ {res.Ok} gravado(s)" + (res.Errors.Count > 0 ? $", {res.Errors.Count} com erro (abaixo)." : ".");
            });
            if (msg.Length > 0) { await Compare(); status.Text = msg + "  " + status.Text; }
        };

        var filter = ChipGroup(["Só diferenças", "Todos"], 0, i => { onlyDiff = i == 0; view.Refresh(); });
        var main = AlmUi.Titled(Header(status, run),
            WithEmpty(list, EmptyState("", "Os registros da origem aparecem aqui, marcados como novo, diferente ou igual ao destino."), () => rows.Count == 0, rows),
            filter);
        var note = Hint("Copia com o mesmo GUID. Dono, usuário, equipe, BU e moeda não são copiados: o destino usa os dele.", 11);
        note.Margin = new Thickness(2, 8, 0, 0);
        var side = new DockPanel();
        DockPanel.SetDock(errors, Dock.Bottom); side.Children.Add(errors);
        side.Children.Add(detail.Root);

        root = Page(null, Split(main, side, 320, 0.55),
            CommandBar("", new StackPanel { Children = { srcField, dstField } }, go), tableBar, presets, note);
        return root;
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  Usuários em lote
    // ══════════════════════════════════════════════════════════════════════════

    public UIElement UsersPanel()
    {
        var list = new ObservableCollection<BulkUser>();
        var status = Status(text: "Liste os usuários do ambiente e selecione os que vão receber a ação.");
        List<NamedItem> roles = [];
        string url = "";
        DockPanel root = null!;

        TextBox envBox = null!;
        var search = Borderless(null, "Buscar por nome ou e-mail (vazio = todos)", 13);
        var disabled = Chip("Incluir desativados");
        var roleCombo = DH.Combo([]);
        var teamCombo = DH.Combo([]);
        var buCombo = DH.Combo([]);

        async Task Load()
        {
            var (u, s, all) = (url, search.Text, disabled.IsChecked == true);
            var found = await Task.Run(() => users.ListUsersAsync(u, s, all));
            list.Clear();
            foreach (var x in found) list.Add(x);
        }

        async Task ListUsers() => await AlmUi.RunAsync(root, status, "Lendo usuários, roles, equipes e BUs...", async _ =>
        {
            url = envBox.Text.Trim();
            var u = url;
            var r = Task.Run(() => users.ListRolesAsync(u));
            var t = Task.Run(() => users.ListTeamsAsync(u));
            var b = Task.Run(() => users.ListBusinessUnitsAsync(u));
            await Load();
            roles = await r;
            roleCombo.ItemsSource = roles.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            teamCombo.ItemsSource = await t;
            buCombo.ItemsSource = await b;
            return $"{list.Count} usuário(s) em {alm.Label(url)}. Selecione na lista (Ctrl/Shift para vários).";
        });
        var envField = alm.EnvField("URL do ambiente, ex.: PRD", out envBox, onEnter: () => _ = ListUsers());
        search.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) _ = ListUsers(); };
        var go = RoundButton("", "Listar usuários (Enter)");
        go.Click += async (_, _) => await ListUsers();

        var cards = CardList(CardTemplate(nameof(BulkUser.FullName), nameof(BulkUser.State), nameof(BulkUser.BusinessUnit), nameof(BulkUser.DomainName),
            badgeColors: [("Ativo", AppTheme.Green), ("Desativado", AppTheme.Gray)], badgeWidth: 80), list);
        cards.SelectionMode = SelectionMode.Extended;
        var selCount = Hint("Nenhum usuário selecionado.", 12);
        cards.SelectionChanged += (_, _) => selCount.Text = $"{cards.SelectedItems.Count} usuário(s) selecionado(s).";
        var all = Secondary("Selecionar todos");
        all.Click += (_, _) => cards.SelectAll();

        var errors = ErrorBox();
        async Task Act(string what, Func<BulkUser, Task> action)
        {
            var sel = cards.SelectedItems.Cast<BulkUser>().ToList();
            if (sel.Count == 0) { status.Text = "Selecione um ou mais usuários na lista."; return; }
            var names = string.Join("\n", sel.Take(10).Select(u => "• " + u.FullName)) + (sel.Count > 10 ? $"\n... e mais {sel.Count - 10}" : "");
            if (!Confirm($"{what} para {sel.Count} usuário(s) em {alm.Label(url)}?\n\n{names}", "Usuários em lote")) return;
            await AlmUi.RunAsync(root, status, what + "...", async p =>
            {
                var errs = await UserBulkService.ForEachAsync(sel, u => Task.Run(() => action(u)), p);
                errors.Text = string.Join("\n", errs);
                await Load();
                return $"✓ {what}: {sel.Count - errs.Count} de {sel.Count} ok" + (errs.Count > 0 ? $", {errs.Count} com erro (abaixo)." : ".");
            });
        }

        string? Pick(ComboBox c, string what)
        {
            var v = c.Text.Trim();
            if (v.Length == 0) status.Text = $"Escolha {what}.";
            return v.Length == 0 ? null : v;
        }
        T? PickItem<T>(ComboBox c, string what) where T : class
        {
            if (c.SelectedItem is T item) return item;
            status.Text = $"Escolha {what} na lista.";
            return null;
        }

        var addRole = Secondary("Atribuir");
        addRole.Click += async (_, _) => { if (Pick(roleCombo, "a role") is { } n) await Act($"Atribuir a role {n}", u => users.AssignRoleAsync(url, u, n, roles)); };
        var delRole = Secondary("Remover");
        delRole.Click += async (_, _) => { if (Pick(roleCombo, "a role") is { } n) await Act($"Remover a role {n}", u => users.RemoveRoleAsync(url, u, n)); };
        var addTeam = Secondary("Adicionar");
        addTeam.Click += async (_, _) => { if (PickItem<NamedItem>(teamCombo, "a equipe") is { } t) await Act($"Adicionar à equipe {t.Name}", u => users.AddToTeamAsync(url, u, t.Id)); };
        var delTeam = Secondary("Remover");
        delTeam.Click += async (_, _) => { if (PickItem<NamedItem>(teamCombo, "a equipe") is { } t) await Act($"Remover da equipe {t.Name}", u => users.RemoveFromTeamAsync(url, u, t.Id)); };
        var move = Secondary("Mover");
        move.ToolTip = "O Dataverse tira as roles ao mudar a BU; as mesmas roles são reaplicadas na BU nova";
        move.Click += async (_, _) =>
        {
            if (PickItem<NamedItem>(buCombo, "a unidade de negócio") is not { } bu) return;
            await Act($"Mover para a BU {bu.Name}", async u =>
            {
                var missing = await users.MoveToBusinessUnitAsync(url, u, bu.Id, roles);
                if (missing.Count > 0) throw new InvalidOperationException($"movido, mas sem as roles {string.Join(", ", missing)} (não existem na BU nova)");
            });
        };
        var noRoles = AppTheme.Button("Tirar todas as roles", AppTheme.Btn.Danger);
        noRoles.Click += async (_, _) => await Act("Tirar todas as roles", u => users.RemoveRoleAsync(url, u, null));
        var disable = AppTheme.Button("Desativar", AppTheme.Btn.Danger);
        disable.Click += async (_, _) => await Act("Desativar", u => users.SetDisabledAsync(url, u, true));
        var enable = Secondary("Reativar");
        enable.Click += async (_, _) => await Act("Reativar", u => users.SetDisabledAsync(url, u, false));

        DockPanel ComboRow(ComboBox c, params UIElement[] buttons)
        {
            var row = new DockPanel();
            var b = Row(6, buttons);
            b.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(b, Dock.Right);
            row.Children.Add(b);
            row.Children.Add(c);
            return row;
        }

        var disableNote = Hint("Usuário sincronizado com o Entra ID pode recusar a desativação: aí bloqueie no Entra ou tire as roles.", 11);
        disableNote.TextWrapping = TextWrapping.Wrap;
        var side = Panel(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new StackPanel
            {
                Children =
                {
                    Title("Ação em lote"),
                    selCount,
                    new Border { Height = 14 },
                    Field("Role (achada pelo nome na BU de cada usuário)", ComboRow(roleCombo, addRole, delRole)),
                    Field("Equipe", ComboRow(teamCombo, addTeam, delTeam)),
                    Field("Unidade de negócio (mantém as roles)", ComboRow(buCombo, move)),
                    Field("Acesso", new WrapPanel { Children = { Row(6, noRoles, disable, enable) } }, 6),
                    disableNote,
                    errors,
                },
            },
        }, 16);

        var main = AlmUi.Titled(Header(status, all),
            WithEmpty(cards, EmptyState("", "Os usuários do ambiente aparecem aqui."), () => list.Count == 0, list));
        root = Page(null, Split(main, side, 340, 0.55),
            CommandBar("", new StackPanel { Children = { envField, SubField("", search) } }, go),
            new WrapPanel { Margin = new Thickness(0, 10, 0, 0), Children = { disabled } });
        return root;
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  Modelos de email e Word
    // ══════════════════════════════════════════════════════════════════════════

    public UIElement TemplatesPanel()
    {
        var items = new ObservableCollection<TemplateItem>();
        var status = Status(text: "Liste os modelos do ambiente de origem.");
        string src = "";
        DockPanel root = null!;

        TextBox srcBox = null!;
        async Task List() => await AlmUi.RunAsync(root, status, "Lendo modelos...", async _ =>
        {
            src = srcBox.Text.Trim();
            var s = src;
            var found = await Task.Run(() => templates.ListAsync(s));
            items.Clear();
            foreach (var t in found) items.Add(t);
            return $"{found.Count(t => t.Kind == "Email")} modelo(s) de email e {found.Count(t => t.Kind != "Email")} de documento em {alm.Label(src)}.";
        });
        var srcField = alm.EnvField("Ambiente de origem, ex.: DEV", out srcBox, onEnter: () => _ = List());
        var go = RoundButton("", "Listar modelos (Enter)");
        go.Click += async (_, _) => await List();

        var view = CollectionViewSource.GetDefaultView(items);
        string kind = "";
        var search = Borderless(null, "Filtrar por nome ou tabela", 13);
        view.Filter = o => o is TemplateItem t && (kind.Length == 0 || t.Kind == kind)
            && (search.Text.Length == 0 || t.Name.Contains(search.Text, StringComparison.OrdinalIgnoreCase) || t.Entity.Contains(search.Text, StringComparison.OrdinalIgnoreCase));
        search.TextChanged += (_, _) => view.Refresh();
        string[] kinds = ["", "Email", "Word", "Excel"];
        var chips = ChipGroup(["Todos", "Email", "Word", "Excel"], 0, i => { kind = kinds[i]; view.Refresh(); });
        var searchBar = Panel(search, 10);
        searchBar.Margin = new Thickness(0, 0, 0, 10);

        var list = CardList(CardTemplate(nameof(TemplateItem.Name), nameof(TemplateItem.Kind), nameof(TemplateItem.Entity), nameof(TemplateItem.Detail),
            badgeColors: [("Email", AppTheme.Blue), ("Word", AppTheme.Purple), ("Excel", AppTheme.Green)], badgeWidth: 56), view);
        list.SelectionMode = SelectionMode.Extended;

        // ── Pré-visualização ──
        var title = Title("Pré-visualização");
        var subject = Hint("Escolha um modelo na lista.", 12.5);
        subject.TextWrapping = TextWrapping.Wrap;
        subject.Margin = new Thickness(0, 4, 0, 10);
        var browser = new WebBrowser { Visibility = Visibility.Collapsed };
        var openDoc = Secondary("Abrir no Word/Excel", "");
        openDoc.Visibility = Visibility.Collapsed;
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not TemplateItem t) return;
            title.Text = t.Name;
            var isEmail = t.Kind == "Email";
            browser.Visibility = isEmail ? Visibility.Visible : Visibility.Collapsed;
            openDoc.Visibility = isEmail ? Visibility.Collapsed : Visibility.Visible;
            if (isEmail)
            {
                subject.Text = "Assunto: " + TemplateService.ToHtml(t.Subject);
                var html = TemplateService.ToHtml(t.Body);
                browser.NavigateToString(Ascii($"<html><head><meta charset=\"utf-8\"></head><body style=\"font-family:Segoe UI;font-size:13px\">{(html.Length == 0 ? "(sem corpo)" : html)}</body></html>"));
            }
            else subject.Text = $"Modelo de {t.Kind} da tabela {t.Entity}. Abra para ver o documento.";
        };
        openDoc.Click += async (_, _) =>
        {
            if (list.SelectedItem is not TemplateItem t || t.Kind == "Email") return;
            await AlmUi.RunAsync(root, status, $"Baixando {t.Name}...", async _ =>
            {
                var bytes = await Task.Run(() => templates.GetDocumentAsync(src, t.Id));
                if (bytes.Length == 0) return "O modelo não tem arquivo.";
                var name = string.Concat(t.Name.Split(Path.GetInvalidFileNameChars())) + (t.Kind == "Excel" ? ".xlsx" : ".docx");
                var file = Path.Combine(Path.GetTempPath(), "Grimorio", name);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await File.WriteAllBytesAsync(file, bytes);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true });
                return $"Aberto: {file}";
            });
        };

        // ── Cópia ──
        var targetField = alm.EnvField("Ambiente de destino, ex.: PRD", out var targetBox, 13);
        var targetBar = Panel(targetField, 10);
        targetBar.Margin = new Thickness(0, 12, 0, 8);
        var errors = ErrorBox();
        var copyBtn = Primary("Copiar selecionados");
        copyBtn.ToolTip = "Cria ou atualiza no destino com o mesmo GUID";
        copyBtn.Click += async (_, _) =>
        {
            var sel = list.SelectedItems.Cast<TemplateItem>().ToList();
            var dst = targetBox.Text.Trim();
            if (sel.Count == 0) { status.Text = "Selecione os modelos na lista (Ctrl/Shift para vários)."; return; }
            if (dst.Length == 0) { status.Text = "Informe o ambiente de destino."; return; }
            var plan = new List<(CopyTable Table, List<CopyRow> Rows)>();
            await AlmUi.RunAsync(root, status, "Comparando com o destino...", async p =>
            {
                foreach (var g in sel.GroupBy(t => t.Table))
                {
                    var table = await Task.Run(() => copy.GetTableAsync(src, g.Key));
                    // shortcut: um filtro "id eq ... or ..." por tabela; para centenas de modelos, dividir em lotes.
                    var filter = string.Join(" or ", g.Select(t => $"{table.PrimaryId} eq {t.Id}"));
                    plan.Add((table, await Task.Run(() => copy.CompareAsync(src, dst, table, filter, p))));
                }
                return "";
            });
            var rows = plan.SelectMany(x => x.Rows).ToList();
            if (rows.Count == 0) return;
            var (novos, difs) = (rows.Count(r => r.Status == "Novo"), rows.Count(r => r.Status == "Diferente"));
            if (novos + difs == 0) { status.Text = $"✓ Os {rows.Count} modelo(s) já estão iguais em {alm.Label(dst)}."; return; }
            if (!Confirm($"Copiar para {alm.Label(dst)}: {novos} novo(s) e {difs} atualização(ões)?\n\n{string.Join("\n", rows.Where(r => r.Status != "Igual").Select(r => $"• {r.Name} ({r.Status})"))}\n\n{dst}",
                    "Copiar modelos")) { status.Text = "Cópia cancelada."; return; }
            await AlmUi.RunAsync(root, status, "Gravando...", async p =>
            {
                var (ok, errs) = (0, new List<string>());
                foreach (var (table, r) in plan)
                {
                    var res = await Task.Run(() => copy.CopyAsync(dst, table, r, p));
                    ok += res.Ok; errs.AddRange(res.Errors);
                }
                errors.Text = string.Join("\n", errs);
                return $"✓ {ok} modelo(s) copiado(s) para {alm.Label(dst)}" + (errs.Count > 0 ? $", {errs.Count} com erro (abaixo)." : ".");
            });
        };

        var copyBox = new StackPanel { Children = { targetBar, Row(8, copyBtn), errors } };
        DockPanel.SetDock(copyBox, Dock.Bottom);
        var preview = new DockPanel();
        var top = new StackPanel { Children = { title, subject, openDoc } };
        DockPanel.SetDock(top, Dock.Top);
        preview.Children.Add(top);
        preview.Children.Add(copyBox);
        preview.Children.Add(browser);
        var side = Panel(preview, 16);

        var main = AlmUi.Titled(Header(status),
            WithEmpty(list, EmptyState("", "Os modelos de email e de documento aparecem aqui."), () => items.Count == 0, items),
            chips, searchBar);
        root = Page(null, Split(main, side, 360, 0.5), CommandBar("", srcField, go));
        return root;
    }

    /// <summary>NavigateToString do WebBrowser estraga acentos: passa tudo para entidades HTML.</summary>
    private static string Ascii(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s) sb.Append(ch < 128 ? ch.ToString() : $"&#{(int)ch};");
        return sb.ToString();
    }
}
