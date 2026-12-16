// =============================================================================
//  RibbonDialogs.cs — Janelas do Ribbon Studio: pedir um texto, escolher numa
//  lista, criar regra, editar o XML e revisar antes de publicar.
// =============================================================================

using D365Assistant.Core.Services.Tools.Ribbon;
using D365Assistant.Views.Theme;
using D365Assistant.Views.Tools.Sections.Viewer;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Xml.Linq;
using static D365Assistant.Views.Tools.Components.ModernUi;

namespace D365Assistant.Views.Tools.Sections.Ribbon;

internal sealed record PickRow(string Id, string Badge, string Detail);

internal static class RibbonDialogs
{
    public static TextBox Box(string text = "", bool multiline = false)
    {
        var box = new TextBox
        {
            Text = text, Style = (Style)DH.Res["DlgField"], Margin = new Thickness(0), FontSize = 12.5, Padding = new Thickness(10, 7, 10, 7),
        };
        if (!multiline) return box;
        box.AcceptsReturn = true;
        box.TextWrapping = TextWrapping.Wrap;
        box.MinHeight = 58;
        box.VerticalContentAlignment = VerticalAlignment.Top;
        return box;
    }

    private static Window Dialog(string title, double width) => new()
    {
        Title = title,
        Width = width,
        Owner = Application.Current.MainWindow,
        ShowInTaskbar = false,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        Style = (Style)DH.Res["DlgWindow"],
    };

    /// <summary>Monta título, conteúdo e botões; validate devolve o aviso que impede de confirmar (null = pode).</summary>
    private static bool Show(Window dialog, UIElement body, string confirm, Func<string?> validate, bool stretch = false)
    {
        var warning = Text("", AppTheme.Red);
        var ok = AppTheme.Button(confirm, AppTheme.Btn.Primary);
        ok.IsDefault = !stretch; // no editor de XML, Enter é quebra de linha
        ok.Click += (_, _) =>
        {
            if (validate() is { } problem) { warning.Text = problem; return; }
            dialog.DialogResult = true;
        };
        var cancel = AppTheme.Button("Cancelar", AppTheme.Btn.Ghost);
        cancel.IsCancel = true;
        var buttons = Row(8, cancel, ok);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var bottom = new StackPanel { Margin = new Thickness(0, 14, 0, 0), Children = { warning, buttons } };
        var head = Title(dialog.Title, 16);
        head.Margin = new Thickness(0, 0, 0, 14);

        var root = new DockPanel { Margin = new Thickness(26, 22, 26, 22) };
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(head);
        root.Children.Add(bottom);
        root.Children.Add(body);
        dialog.Content = root;
        return dialog.ShowDialog() == true;
    }

    private static TextBlock Text(string text, System.Windows.Media.Color color) => new()
    {
        Text = text, FontSize = 12.5, Foreground = AppTheme.Brush(color), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
    };

    public static string? Ask(string title, string label, string confirm)
    {
        var dialog = Dialog(title, 420);
        var box = Box();
        dialog.Loaded += (_, _) => box.Focus();
        return Show(dialog, Field(label, box, 0), confirm, () => box.Text.Trim().Length == 0 ? "Preencha o campo." : null) ? box.Text.Trim() : null;
    }

    public static string? Pick(string title, List<PickRow> rows)
    {
        var dialog = Dialog(title, 640);
        var list = CardList(CardTemplate(nameof(PickRow.Id), rows.Any(r => r.Badge.Length > 0) ? nameof(PickRow.Badge) : null, sub: nameof(PickRow.Detail),
            badgeColors: [("Seu", AppTheme.Blue)], badgeWidth: 64), rows);
        list.Height = 400;
        var filter = Box();
        filter.Margin = new Thickness(0, 0, 0, 10);
        filter.TextChanged += (_, _) => list.ItemsSource = rows
            .Where(r => r.Id.Contains(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase) || r.Detail.Contains(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        dialog.Loaded += (_, _) => filter.Focus();
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItem is not null) dialog.DialogResult = true; };
        return Show(dialog, new StackPanel { Children = { Field("Filtrar", filter, 0), list } }, "Escolher",
            () => list.SelectedItem is null ? "Escolha um item da lista." : null) ? ((PickRow)list.SelectedItem).Id : null;
    }

    public static bool Review(List<RibbonChange> changes, string table, string environment, string url)
    {
        var dialog = Dialog($"Publicar {table} em {environment}", 640);
        var list = CardList(CardTemplate(nameof(RibbonChange.Id), nameof(RibbonChange.Status), sub: nameof(RibbonChange.Type),
            badgeColors: [("Novo", AppTheme.Green), ("Alterado", AppTheme.Yellow), ("Removido", AppTheme.Red)], badgeWidth: 76), changes);
        list.MaxHeight = 340;
        var info = Text($"{url}\n{changes.Count} mudança(s). O ribbon atual fica guardado em Backups antes de publicar. Costuma levar alguns minutos.", AppTheme.TextSub);
        return Show(dialog, new StackPanel { Children = { info, list } }, $"Publicar em {environment}", () => null);
    }

    public static string? EditXml(string xml)
    {
        var dialog = Dialog("RibbonDiffXml do rascunho", 1000);
        dialog.SizeToContent = SizeToContent.Manual;
        dialog.ResizeMode = ResizeMode.CanResize;
        dialog.Height = 720;
        var editor = SyntaxHighlighter.MakeEditable(SyntaxHighlighter.Build(xml, ContentLanguage.Html));
        var ok = Show(dialog, new Border { CornerRadius = new CornerRadius(10), ClipToBounds = true, Child = editor }, "Aplicar ao rascunho", () =>
        {
            try { RibbonDraft.ParseDiff(SyntaxHighlighter.GetText(editor)); return null; }
            catch (Exception ex) when (ex is System.Xml.XmlException or InvalidOperationException) { return ex.Message; }
        }, stretch: true);
        return ok ? SyntaxHighlighter.GetText(editor) : null;
    }

    // ── Nova regra ────────────────────────────────────────────────────────────

    public static (string Id, XElement Step)? NewRule(RuleKind kind, string idPrefix, string table)
    {
        var dialog = Dialog(kind == RuleKind.Enable ? "Nova regra de habilitação" : "Nova regra de exibição", 460);
        var id = Box(idPrefix);
        var fields = new StackPanel();
        Func<XElement> build = null!;
        Func<string?> check = null!;

        TextBox Add(string label, string value = "")
        {
            var box = Box(value);
            fields.Children.Add(Field(label, box, 10));
            return box;
        }
        ComboBox AddList(string label, params string[] values)
        {
            var box = new ComboBox { MinHeight = 34, ItemsSource = values, SelectedIndex = 0 };
            fields.Children.Add(Field(label, box, 10));
            return box;
        }
        static string? Required(params TextBox[] boxes) => boxes.Any(b => b.Text.Trim().Length == 0) ? "Preencha todos os campos." : null;
        static XElement Xml(string name, params (string Name, string Value)[] attributes) =>
            new(name, attributes.Where(a => a.Value.Length > 0).Select(a => new XAttribute(a.Name, a.Value)));

        void Selection()
        {
            var (min, max) = (Add("Mínimo selecionado", "1"), Add("Máximo selecionado (vazio = sem limite)", "1"));
            build = () => Xml("SelectionCountRule", ("AppliesTo", "SelectedEntity"), ("Minimum", min.Text.Trim()), ("Maximum", max.Text.Trim()));
            check = () => int.TryParse(min.Text, out var lo) && lo >= 0 && (max.Text.Trim().Length == 0 || (int.TryParse(max.Text, out var hi) && hi >= lo))
                ? null : "Use números inteiros, com o máximo maior ou igual ao mínimo.";
        }
        void Script()
        {
            var (library, function, parameters) = (Add("Web resource"), Add("Função (devolve true ou false)"), Add("Parâmetros, separados por vírgula", "PrimaryControl"));
            build = () =>
            {
                var rule = Xml("CustomRule", ("FunctionName", function.Text.Trim()), ("Library", RibbonDraft.Library(library.Text)), ("Default", "false"));
                foreach (var p in parameters.Text.Split(',', ';').Select(p => p.Trim()).Where(p => p.Length > 0)) rule.Add(Xml("CrmParameter", ("Value", p)));
                return rule;
            };
            check = () => Required(library, function);
        }
        void Value()
        {
            var (field, value) = (Add("Coluna (nome lógico)", "statecode"), Add("Valor", "0"));
            build = () => Xml("ValueRule", ("Field", field.Text.Trim()), ("Value", value.Text.Trim()));
            check = () => Required(field, value);
        }
        void State()
        {
            var state = AddList("Estado do formulário", "Existing", "Create", "ReadOnly", "Disabled", "BulkEdit");
            build = () => Xml("FormStateRule", ("State", (string)state.SelectedItem));
            check = () => null;
        }
        void Privilege()
        {
            var entity = Add("Tabela", table);
            var type = AddList("Privilégio", "Write", "Read", "Create", "Delete", "Append", "AppendTo", "Assign", "Share");
            var depth = AddList("Nível mínimo", "Basic", "Local", "Deep", "Global");
            build = () => Xml("EntityPrivilegeRule", ("EntityName", entity.Text.Trim()), ("PrivilegeType", (string)type.SelectedItem), ("PrivilegeDepth", (string)depth.SelectedItem));
            check = () => Required(entity);
        }

        (string Name, Action Build)[] types = kind == RuleKind.Enable
            ? [("Quantidade de registros selecionados", Selection), ("Função JavaScript", Script), ("Valor de uma coluna", Value), ("Estado do formulário", State)]
            : [("Privilégio na tabela", Privilege), ("Valor de uma coluna", Value), ("Estado do formulário", State)];
        var type = new ComboBox { MinHeight = 34, ItemsSource = types.Select(t => t.Name).ToList() };
        type.SelectionChanged += (_, _) => { fields.Children.Clear(); types[type.SelectedIndex].Build(); };
        type.SelectedIndex = 0;

        var body = new StackPanel { Children = { Field("Id da regra", id, 10), Field("Tipo", type, 10), fields } };
        dialog.Loaded += (_, _) => { id.Focus(); id.CaretIndex = id.Text.Length; };
        return Show(dialog, body, "Criar e usar", () => id.Text.Trim().Length == 0 || id.Text.Trim() == idPrefix ? "Complete o Id da regra." : check())
            ? (id.Text.Trim(), build()) : null;
    }
}
