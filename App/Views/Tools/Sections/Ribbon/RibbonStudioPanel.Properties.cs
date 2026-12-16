// =============================================================================
//  RibbonStudioPanel.Properties.cs — Painel da direita do Ribbon Studio: campos
//  do botão, comando e regras (Editar) ou o motivo de aparecer ou não (Simular).
// =============================================================================

using D365Assistant.Core.Services.Tools.Ribbon;
using D365Assistant.Views.Theme;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections.Ribbon;

public sealed partial class RibbonStudioPanel
{
    private int _language = 1033;

    private void RenderProperties()
    {
        _properties.Children.Clear();
        _fieldErrors.Clear(); // os campos voltam a mostrar o que está no rascunho
        if (_draft is null || Selected is not { } node)
        {
            _properties.Children.Add(Hint(_simulating ? "Clique num botão da barra para ver por que ele aparece ou não." : "Escolha um botão para ver e editar.", 12.5));
            return;
        }

        var editable = node.Mine && _draft.CanEdit(node.Id);
        _properties.Children.Add(Title(node.Label));
        _properties.Children.Add(Hint(node.Kind switch
        {
            "Tab" => "Aba",
            "Group" => "Grupo",
            "Button" => "Botão",
            _ => "Menu",
        } + (node.Mine ? " · customizado pela sua equipe" : " · padrão ou de outra solução")));
        var id = ReadOnlyText(node.Id);
        id.Margin = new Thickness(0, 8, 0, 4);
        _properties.Children.Add(id);

        if (node.Kind is "Tab" or "Group") return;
        if (_simulating) RenderVerdict(node);
        else if (editable) RenderEditor(node);
        else RenderReadOnly(node);
    }

    // ── Peças ─────────────────────────────────────────────────────────────────

    private static TextBox ReadOnlyText(string text) => new()
    {
        Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
        Foreground = AppTheme.Brush(AppTheme.TextSub), FontFamily = new FontFamily(MonoFont), FontSize = 11.5,
    };

    private static TextBlock Section(string text)
    {
        var t = Text(text, 12.5, bold: true);
        t.Margin = new Thickness(0, 16, 0, 8);
        return t;
    }

    private static Button SmallButton(string text, Action click, AppTheme.Btn kind = AppTheme.Btn.Secondary)
    {
        var b = AppTheme.Button(text, kind, small: true);
        b.Margin = new Thickness(0, 0, 6, 6);
        b.HorizontalAlignment = HorizontalAlignment.Left;
        b.Click += (_, _) => click();
        return b;
    }

    private static Button LinkButton(string text, Action click)
    {
        var b = SmallButton(text, click, AppTheme.Btn.Ghost);
        b.Foreground = AppTheme.Brush(AppTheme.Accent);
        b.Padding = new Thickness(0, 2, 0, 2);
        return b;
    }

    /// <summary>Grava um campo e lembra se o valor foi recusado. group: campos que só valem juntos.</summary>
    private void CommitField(object group, Action<RibbonDraft> edit)
    {
        if (TryEdit(edit)) { _fieldErrors.Remove(group); _status.Text = ""; }
        else _fieldErrors[group] = _status.Text.TrimStart('✗', ' ');
        RenderAfterFieldEdit();
    }

    /// <summary>Caixa que grava ao sair dela, com Enter ou antes da próxima ação.</summary>
    private TextBox Input(string text, Action<RibbonDraft, string> commit, bool multiline = false, object? group = null)
    {
        var box = RibbonDialogs.Box(text, multiline);
        var saved = text;
        void Commit()
        {
            if (box.Text == saved) return;
            saved = box.Text;
            CommitField(group ?? box, d => commit(d, box.Text));
        }
        box.GotKeyboardFocus += (_, _) => _pendingCommit = Commit;
        box.LostKeyboardFocus += (_, _) => { _pendingCommit = null; Commit(); };
        if (!multiline) box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Commit(); };
        return box;
    }

    // ── Editar ────────────────────────────────────────────────────────────────

    private void RenderEditor(RibbonNode node)
    {
        var draft = _draft!;
        var languages = draft.Languages(node.Id);
        if (!languages.Contains(_language)) languages.Add(_language);

        var chips = ChipGroup(languages.Select(l => LanguageName(l) + (l == draft.BaseLanguage ? " · base" : "")).ToList(), languages.IndexOf(_language),
            i => { CommitPending(); _language = languages[i]; RenderProperties(); });
        var missing = _doc!.Languages.Except(languages).ToList();
        if (missing.Count > 0)
        {
            var add = AppTheme.Button("+", AppTheme.Btn.Ghost, small: true);
            add.ToolTip = "Adicionar idioma";
            add.Click += (_, _) =>
            {
                var menu = new ContextMenu { PlacementTarget = add };
                foreach (var l in missing)
                {
                    var item = new MenuItem { Header = LanguageName(l) };
                    item.Click += (_, _) => { CommitPending(); _language = l; RenderProperties(); };
                    menu.Items.Add(item);
                }
                menu.IsOpen = true;
            };
            chips.Children.Add(add);
        }
        chips.Margin = new Thickness(0, 8, 0, 6);
        _properties.Children.Add(chips);

        var language = _language;
        UIElement TextField(string label, string attribute, bool multiline = false) =>
            Field(label, Input(draft.GetText(node.Id, attribute, language), (d, v) => d.SetText(node.Id, attribute, language, v), multiline), 10);
        _properties.Children.Add(TextField("Rótulo", "LabelText"));
        _properties.Children.Add(TextField("Título da dica", "ToolTipTitle"));
        _properties.Children.Add(TextField("Texto da dica", "ToolTipDescription", multiline: true));

        var icon = new ComboBox { IsEditable = true, MinHeight = 34, ItemsSource = Glyphs.Keys.Order().ToList(), Text = node.Icon, ToolTip = "Nome de um ícone do Dynamics ou $webresource:nome.svg" };
        var savedIcon = node.Icon;
        void CommitIcon()
        {
            if (icon.Text == savedIcon) return;
            savedIcon = icon.Text;
            CommitField(icon, d => d.SetIcon(node.Id, icon.Text));
        }
        icon.GotKeyboardFocus += (_, _) => _pendingCommit = CommitIcon;
        icon.LostKeyboardFocus += (_, _) => { if (!icon.IsKeyboardFocusWithin && !icon.IsDropDownOpen) CommitIcon(); };
        icon.DropDownClosed += (_, _) => CommitIcon();
        _properties.Children.Add(Field("Ícone", icon, 10));
        _properties.Children.Add(Field("Sequência (posição no grupo)", Input(node.Sequence.ToString(), (d, v) =>
        {
            if (!int.TryParse(v, out var s) || s < 0) throw new InvalidOperationException("A sequência precisa ser um número inteiro.");
            d.SetSequence(node.Id, s);
        }), 4));

        RenderCommand(node, editable: true);

        _properties.Children.Add(Section("Botão"));
        var row = new WrapPanel();
        if (node.Kind == "Button")
            row.Children.Add(SmallButton("Duplicar", () => Apply(d => _selectedId = d.Duplicate(_place, Fresh(d, node), Prefix), "Cópia criada com o mesmo comando do original.")));
        row.Children.Add(SmallButton("Excluir", () => Apply(d => d.Delete(node.Id), "Botão excluído do rascunho. Ctrl+Z desfaz."), AppTheme.Btn.Danger));
        _properties.Children.Add(row);
    }

    private void RenderReadOnly(RibbonNode node)
    {
        var note = Hint(node.Mine
            ? "Este item fica dentro de um menu da sua equipe. Edite pelo XML."
            : "Você pode ocultar este botão ou criar uma cópia sua a partir dele.", 12);
        note.Margin = new Thickness(0, 8, 0, 10);
        _properties.Children.Add(note);
        var row = new WrapPanel();
        if (!node.Mine)
            row.Children.Add(node.Hidden
                ? SmallButton("Reexibir", () => Apply(d => d.Unhide(node.Id)))
                : SmallButton("Ocultar", () => Apply(d => d.Hide(node.Id, Prefix), "Oculto no rascunho.")));
        // Duplicar põe a cópia direto num grupo; itens de menu não têm esse lugar.
        if (node.Kind == "Button" && RibbonDraft.Buttons(_tabs).Contains(node))
            row.Children.Add(SmallButton("Duplicar", () => Apply(d => _selectedId = d.Duplicate(_place, node, Prefix), "Cópia criada com o mesmo comando do original.")));
        _properties.Children.Add(row);
        RenderCommand(node, editable: false);
    }

    private void RenderCommand(RibbonNode node, bool editable)
    {
        var draft = _draft!;
        _properties.Children.Add(Section("Comando"));
        _properties.Children.Add(ReadOnlyText(node.Command.Length > 0 ? node.Command : "(nenhum)"));
        var own = editable && draft.IsMyCommand(node.Command);
        if (editable)
        {
            var row = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            row.Children.Add(SmallButton("Trocar", () =>
            {
                var rows = draft.Commands().Select(c => new PickRow(c.Id, c.Custom ? "Seu" : "Padrão", c.Rules)).ToList();
                if (RibbonDialogs.Pick("Escolher comando", rows) is { } id) Apply(d => d.SetCommand(node.Id, id));
            }));
            if (!own) row.Children.Add(SmallButton("Criar comando próprio", () => Apply(d => d.OwnCommand(node.Id, Prefix), "Comando copiado. Agora a ação e as regras são editáveis.")));
            _properties.Children.Add(row);
            var sharing = RibbonDraft.Flatten(_tabs).Count(n => n.Command == node.Command && n.Id != node.Id);
            if (own && sharing > 0)
                _properties.Children.Add(Hint($"Outros {sharing} botão(ões) daqui usam este comando: mudar a ação ou as regras afeta todos."));
        }

        RenderAction(node.Command, own);
        RenderRules(node.Command, RuleKind.Enable, own);
        RenderRules(node.Command, RuleKind.Display, own);
    }

    private void RenderAction(string command, bool own)
    {
        var action = _draft!.GetAction(command);
        _properties.Children.Add(Section("Ação"));
        if (!own || action is { Simple: false })
        {
            _properties.Children.Add(Hint(action switch
            {
                null => "Nenhuma ação.",
                { Type: "JavaScript" } => $"{action.Function}({string.Join(", ", action.Parameters)}) em {action.Target}",
                { Type: "URL" } => $"Abre {action.Target}",
                _ => action.Type,
            } + (own ? "\nTem partes que só o XML mostra; edite por lá." : ""), 12));
            if (action is { Type: "JavaScript", Target.Length: > 0 }) _properties.Children.Add(LinkButton("Abrir script", () => OpenScript(action.Target)));
            return;
        }

        var host = new StackPanel();
        void JavaScript()
        {
            host.Children.Clear();
            var js = action?.Type == "JavaScript" ? action : null;
            var (function, library, parameters) = (js?.Function ?? "", js?.Target ?? "", string.Join(", ", js?.Parameters ?? []));
            // Função e web resource só valem juntos: grava quando os dois estiverem preenchidos.
            void Save(RibbonDraft d)
            {
                if (js is null && (function + library + parameters).Trim().Length == 0) return;
                if (library.Trim().Length == 0) throw new InvalidOperationException("Falta o web resource da ação.");
                if (function.Trim().Length == 0) throw new InvalidOperationException("Falta a função da ação.");
                d.SetJavaScript(command, function, library, parameters.Split(',', ';'));
            }
            host.Children.Add(Field("Web resource", Input(library, (d, v) => { library = v; Save(d); }, group: host), 4));
            var links = new WrapPanel();
            links.Children.Add(LinkButton("Escolher", () =>
            {
                var rows = _draft!.Libraries().Select(l => new PickRow(l, "", "já usado neste ribbon")).ToList();
                if (RibbonDialogs.Pick("Web resource", rows) is not { } chosen) return;
                library = chosen;
                if (function.Trim().Length > 0) Apply(Save);
                else
                {
                    action = new RibbonAction("JavaScript", function, library, [], true);
                    JavaScript();
                    CommitField(host, _ => throw new InvalidOperationException("Falta a função da ação."));
                }
            }));
            if (library.Length > 0) links.Children.Add(LinkButton("Abrir script", () => OpenScript(RibbonDraft.WebResourceName(library))));
            host.Children.Add(links);
            host.Children.Add(Field("Função", Input(function, (d, v) => { function = v; Save(d); }, group: host), 10));
            var p = Input(parameters, (d, v) => { parameters = v; Save(d); }, group: host);
            p.ToolTip = "Separe por vírgula. Comuns: PrimaryControl, SelectedControl, SelectedControlSelectedItemIds, SelectedControlSelectedItemReferences, FirstPrimaryItemId";
            host.Children.Add(Field("Parâmetros (ex.: PrimaryControl, SelectedControl)", p, 4));
        }
        void Url()
        {
            host.Children.Clear();
            host.Children.Add(Field("Endereço", Input(action?.Type == "URL" ? action.Target : "", (d, v) => d.SetUrl(command, v), group: host), 4));
        }
        var isUrl = action?.Type == "URL";
        _properties.Children.Add(ChipGroup(["JavaScript", "Abrir URL"], isUrl ? 1 : 0, i =>
        {
            CommitPending();
            _fieldErrors.Remove(host);
            action = _draft!.GetAction(command); // pode ter mudado desde que o painel foi montado
            if (i == 1) Url(); else JavaScript();
        }));
        _properties.Children.Add(host);
        if (isUrl) Url(); else JavaScript();
    }

    private void RenderRules(string command, RuleKind kind, bool own)
    {
        var draft = _draft!;
        _properties.Children.Add(Section(kind == RuleKind.Enable ? "Regras de habilitação" : "Regras de exibição"));
        var rules = draft.CommandRules(command, kind);
        if (rules.Count == 0) _properties.Children.Add(Hint("Nenhuma regra."));
        foreach (var id in rules)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
            if (own)
            {
                var remove = IconButton("\uE711", $"Tirar a regra {id} do comando", () => Apply(d => d.RemoveRule(command, kind, id)));
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
            }
            row.Children.Add(ReadOnlyText(id));
            row.ToolTip = draft.FindRule(kind, id)?.ToString() ?? "Definição não veio no ribbon";
            _properties.Children.Add(row);
        }
        if (!own) return;
        var add = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        add.Children.Add(SmallButton("Usar existente", () =>
        {
            var rows = draft.Rules(kind).Select(r => new PickRow(r.Id, r.Mine ? "Seu" : "Padrão", r.Steps)).ToList();
            if (RibbonDialogs.Pick("Escolher regra", rows) is { } id) Apply(d => d.AddRule(command, kind, id));
        }));
        add.Children.Add(SmallButton("Nova regra", () =>
        {
            if (RibbonDialogs.NewRule(kind, $"{Prefix}.{draft.Table}.", draft.Table) is { } rule) Apply(d => d.CreateRule(command, kind, rule.Id, rule.Step));
        }));
        _properties.Children.Add(add);
    }

    private static string LanguageName(int lcid)
    {
        try { return CultureInfo.GetCultureInfo(lcid) is var c ? CultureInfo.CurrentCulture.TextInfo.ToTitleCase(c.Parent.DisplayName) : ""; }
        catch (CultureNotFoundException) { return lcid.ToString(); }
    }

    // ── Simular ───────────────────────────────────────────────────────────────

    private void RenderVerdict(RibbonNode node)
    {
        static (string Glyph, Color Color) Mark(Verdict v) => v switch
        {
            Verdict.Yes => ("\uE73E", AppTheme.Green),
            Verdict.No => ("\uE711", AppTheme.Red),
            _ => ("\uE9CE", AppTheme.Yellow),
        };
        var path = PathTo(node.Id);
        var hidden = path.Any(n => n.Hidden);
        var result = RibbonSimulator.Evaluate(_draft!, path, Context);
        var (glyph, color) = Mark(result.Verdict);
        var head = Row(9, Icon(glyph, 14, color), Text(result.Verdict switch
        {
            Verdict.Yes => "Aparece",
            Verdict.No => "Não aparece",
            _ => "Não dá para afirmar",
        }, 14, bold: true));
        head.Margin = new Thickness(0, 12, 0, 6);
        _properties.Children.Add(head);
        _properties.Children.Add(Hint(hidden ? "Foi ocultado pela sua equipe." : result.Verdict switch
        {
            Verdict.Yes => result.Rules.Count == 0 ? "O comando não tem regras." : "Todas as regras passam.",
            Verdict.No => "Pelo menos uma regra falha.",
            _ => "Nenhuma regra falha, mas há as que só a página real responde.",
        }, 12));

        foreach (var r in result.Rules.OrderBy(r => r.Verdict == Verdict.No ? 0 : r.Verdict == Verdict.Unknown ? 1 : 2))
        {
            var (g, c) = Mark(r.Verdict);
            var text = new StackPanel();
            text.Children.Add(ReadOnlyText(r.Id));
            text.Children.Add(Hint($"{(r.Kind == RuleKind.Enable ? "Habilitação" : "Exibição")}: {r.Reason}", 12));
            if (r.Library is { } library) text.Children.Add(LinkButton("Abrir script", () => OpenScript(library)));
            var mark = Icon(g, 12, c);
            mark.VerticalAlignment = VerticalAlignment.Top;
            mark.Margin = new Thickness(0, 3, 9, 0);
            var row = new DockPanel { Children = { mark, text } };
            _properties.Children.Add(new Border
            {
                Child = row, BorderBrush = AppTheme.Brush(AppTheme.Border), BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(0, 9, 0, 9), Margin = new Thickness(0, 10, 0, 0),
            });
        }
        var check = SmallButton("Abrir com o Command Checker", OpenCommandChecker);
        check.Margin = new Thickness(0, 14, 0, 0);
        _properties.Children.Add(check);
    }
}
