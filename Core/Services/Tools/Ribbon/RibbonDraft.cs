// =============================================================================
//  RibbonDraft.cs — Rascunho do ribbon de uma tabela. Junta o ribbon completo do
//  ambiente (só leitura) com o RibbonDiffXml (o que a equipe customizou) e faz
//  as edições no diff, com desfazer/refazer. Nada aqui fala com o Dataverse.
// =============================================================================

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace D365Assistant.Core.Services.Tools.Ribbon;

public enum RibbonPlace { Grid, Form, SubGrid }
public enum RuleKind { Enable, Display }

/// <summary>Aba, grupo ou controle já com rótulo resolvido e filhos em ordem.</summary>
public sealed class RibbonNode
{
    public required string Id { get; init; }
    public required string Kind { get; init; } // Tab, Group, Button, FlyoutAnchor, SplitButton...
    public required string Label { get; init; }
    public required XElement Xml { get; init; }
    public string Command { get; init; } = "";
    public string Icon { get; init; } = "";
    public int Sequence { get; init; }
    /// <summary>Está no diff da equipe (o resto é padrão ou de solução gerenciada).</summary>
    public bool Mine { get; init; }
    /// <summary>Oculto pelo rascunho.</summary>
    public bool Hidden { get; init; }
    /// <summary>Id do elemento Controls: o que o grupo contém, ou onde o controle está.</summary>
    public string ControlsId { get; init; } = "";
    public List<RibbonNode> Children { get; } = [];
}

public sealed record RibbonChange(string Status, string Type, string Id);

/// <summary>Primeira ação do comando. Simple = dá para editar pelo formulário sem perder nada.</summary>
public sealed record RibbonAction(string Type, string Function, string Target, IReadOnlyList<string> Parameters, bool Simple);

public sealed class RibbonDraft
{
    private const string LocPrefix = "$LocLabels:";
    private const string ChildrenSuffix = "._children";
    private static readonly string[] CommandAttributes = ["Command", "PopulateQueryCommand", "QueryCommand"];
    private static readonly string[] Sections = ["CustomActions", "Templates", "CommandDefinitions", "RuleDefinitions", "LocLabels"];

    private readonly XElement _full;
    private readonly XElement _original;
    private readonly Dictionary<string, XElement> _fullCommands;
    private readonly Dictionary<string, XElement> _fullRules;
    // O que a equipe já publicou também vem no ribbon completo, mas some de lá se sair do rascunho.
    private readonly HashSet<string> _publishedCommands, _publishedRules;
    private readonly Stack<string> _undo = new();
    private readonly Stack<string> _redo = new();

    public string Table { get; }
    public string FullXml { get; }
    public int BaseLanguage { get; }
    public XElement Diff { get; private set; }
    public string DiffXml => Diff.ToString();

    public RibbonDraft(string table, string fullXml, string diffXml, int baseLanguage = 1033)
    {
        (Table, FullXml, BaseLanguage) = (table, fullXml, baseLanguage);
        _full = XElement.Parse(fullXml);
        _original = ParseDiff(diffXml);
        Diff = ParseDiff(diffXml);
        _fullCommands = ById(_full.Descendants("CommandDefinition"), c => Attr(c, "Id"));
        _fullRules = ById(_full.Descendants("RuleDefinitions").SelectMany(RuleElements), RuleKey);
        _publishedCommands = _original.Elements("CommandDefinitions").Elements().Select(c => Attr(c, "Id")).ToHashSet();
        _publishedRules = _original.Elements("RuleDefinitions").SelectMany(RuleElements).Select(RuleKey).ToHashSet();
    }

    // ── Histórico ─────────────────────────────────────────────────────────────

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public void Undo() => Step(_undo, _redo);
    public void Redo() => Step(_redo, _undo);

    private void Step(Stack<string> from, Stack<string> to)
    {
        if (from.Count == 0) return;
        to.Push(DiffXml);
        Diff = ParseDiff(from.Pop());
    }

    /// <summary>Faz a edição como um passo só do desfazer. Se ela falhar, o rascunho volta ao que era.</summary>
    private T Mutate<T>(Func<T> edit)
    {
        var before = DiffXml;
        try
        {
            var result = edit();
            if (DiffXml != before) { _undo.Push(before); _redo.Clear(); }
            return result;
        }
        catch { Diff = ParseDiff(before); throw; }
    }

    private void Edit(Action edit) => Mutate(() => { edit(); return true; });

    /// <summary>Troca o rascunho inteiro (editor de XML ou backup).</summary>
    public void ReplaceXml(string xml)
    {
        var parsed = ParseDiff(xml);
        Edit(() => Diff = parsed);
    }

    public static XElement ParseDiff(string xml)
    {
        var x = XElement.Parse(xml);
        return x.Name == "RibbonDiffXml" ? x : throw new InvalidOperationException("O XML precisa começar com <RibbonDiffXml>.");
    }

    // ── Comparação ────────────────────────────────────────────────────────────

    public List<RibbonChange> Changes() => Compare(_original, Diff);

    /// <summary>Mesmo conteúdo, sem contar espaços, ordem de atributos e ordem dos itens.</summary>
    public static bool Same(string diffA, string diffB) => Compare(ParseDiff(diffA), ParseDiff(diffB)).Count == 0;

    private static List<RibbonChange> Compare(XElement before, XElement after)
    {
        var (a, b) = (Index(before), Index(after));
        return a.Keys.Union(b.Keys)
            .Where(k => a.GetValueOrDefault(k) != b.GetValueOrDefault(k))
            .Select(k => new RibbonChange(!a.ContainsKey(k) ? "Novo" : !b.ContainsKey(k) ? "Removido" : "Alterado", k.Type, k.Id))
            .OrderBy(c => c.Type).ThenBy(c => c.Id).ToList();
    }

    private static Dictionary<(string Type, string Id), string> Index(XElement diff)
    {
        var items = new Dictionary<(string, string), string>();
        // Dois itens com o mesmo Id: soma os dois, para nenhum sumir da comparação.
        void Add(string type, string id, XElement e) => items[(type, id)] = items.GetValueOrDefault((type, id)) + Canonical(e);

        foreach (var e in diff.Elements("CustomActions").Elements())
            if (e.Name == "HideCustomAction") Add("Ocultar", Attr(e, "Location"), e);
            else Add("Botão", Attr(Definition(e), "Id") is { Length: > 0 } id ? id : Attr(e, "Id"), e);
        foreach (var e in diff.Elements("Templates").Elements().Where(t => t.HasElements)) Add("Modelo", Attr(e, "Id"), e);
        foreach (var e in diff.Elements("CommandDefinitions").Elements()) Add("Comando", Attr(e, "Id"), e);
        foreach (var e in diff.Elements("RuleDefinitions").Elements().Elements())
            Add(e.Name == "EnableRule" ? "Regra de habilitação" : "Regra de exibição", Attr(e, "Id"), e);
        foreach (var e in diff.Elements("LocLabels").Elements()) Add("Texto", Attr(e, "Id"), e);
        return items;
    }

    private static string Canonical(XElement e)
    {
        var attrs = string.Concat(e.Attributes().Where(a => !a.IsNamespaceDeclaration).OrderBy(a => a.Name.LocalName, StringComparer.Ordinal)
            .Select(a => $" {a.Name.LocalName}='{a.Value}'"));
        var children = e.Elements().Select(Canonical);
        if (e.Name == "Titles") children = children.Order(StringComparer.Ordinal);
        return $"<{e.Name.LocalName}{attrs}>{string.Concat(children)}{(e.HasElements ? "" : e.Value.Trim())}</>";
    }

    // ── Árvore ────────────────────────────────────────────────────────────────

    private static string Marker(RibbonPlace p) => p switch
    {
        RibbonPlace.Grid => ".HomepageGrid.",
        RibbonPlace.Form => ".Form.",
        _ => ".SubGrid.",
    };

    public List<RibbonNode> Tree(RibbonPlace place)
    {
        var tabs = Merge(place).Tabs;
        var hidden = HiddenIds().ToHashSet();
        var mine = Diff.Elements("CustomActions").Elements("CustomAction").Elements("CommandUIDefinition")
            .Descendants().Select(e => Attr(e, "Id")).ToHashSet();

        RibbonNode Node(XElement e, string controlsId) => new()
        {
            Id = Attr(e, "Id"),
            Kind = e.Name.LocalName,
            Label = DisplayText(e),
            Xml = e,
            Command = Attr(e, "Command"),
            Icon = Attr(e, "ModernImage"),
            Sequence = Seq(e),
            Mine = mine.Contains(Attr(e, "Id")),
            Hidden = hidden.Contains(Attr(e, "Id")),
            ControlsId = controlsId,
        };
        void AddControls(RibbonNode parent, XElement? controls)
        {
            foreach (var c in Ordered(controls))
            {
                var node = Node(c, Attr(controls, "Id"));
                foreach (var section in c.Elements("Menu").SelectMany(Ordered))
                    AddControls(node, section.Element("Controls"));
                parent.Children.Add(node);
            }
        }

        var result = new List<RibbonNode>();
        foreach (var t in Ordered(tabs))
        {
            var tab = Node(t, "");
            foreach (var g in Ordered(t.Element("Groups")))
            {
                var controls = g.Element("Controls");
                var group = Node(g, controls is null ? Attr(g, "Id") + ".Controls" : Attr(controls, "Id"));
                AddControls(group, controls);
                tab.Children.Add(group);
            }
            result.Add(tab);
        }
        return result;
    }

    /// <summary>Abas do ribbon completo com o rascunho aplicado, e as ações do diff que couberam nelas.</summary>
    private (XElement Tabs, HashSet<XElement> Placed) Merge(RibbonPlace place)
    {
        var tabs = new XElement("Tabs", _full.Descendants("Tab").Where(t => Attr(t, "Id").Contains(Marker(place))));
        // O que este diff já publicou sai, e volta pela versão do rascunho.
        var published = _original.Elements("CustomActions").Elements("CustomAction")
            .Where(a => Attr(a, "Location").EndsWith(ChildrenSuffix, StringComparison.Ordinal))
            .Select(a => Attr(Definition(a), "Id")).Where(id => id.Length > 0).ToHashSet();
        foreach (var e in tabs.Descendants().Where(e => published.Contains(Attr(e, "Id"))).ToList()) e.Remove();

        var ids = ById(tabs.Descendants(), e => Attr(e, "Id"));
        var placed = new HashSet<XElement>();
        // Um botão pode estar num grupo também criado no diff: repete até não entrar mais nada.
        var pending = Diff.Elements("CustomActions").Elements("CustomAction").Where(a => Definition(a) is not null).ToList();
        for (var progress = true; progress;)
        {
            progress = false;
            foreach (var action in pending.ToList())
            {
                var location = Attr(action, "Location");
                var insert = location.EndsWith(ChildrenSuffix, StringComparison.Ordinal);
                if (!ids.TryGetValue(insert ? location[..^ChildrenSuffix.Length] : location, out var target)) continue;
                var element = new XElement(Definition(action)!);
                if (Attr(action, "Sequence") is { Length: > 0 } s) element.SetAttributeValue("Sequence", s);
                if (insert) target.Add(element); else target.ReplaceWith(element);
                foreach (var e in element.DescendantsAndSelf().Where(e => Attr(e, "Id").Length > 0)) ids[Attr(e, "Id")] = e;
                placed.Add(action);
                pending.Remove(action);
                progress = true;
            }
        }
        return (tabs, placed);
    }

    /// <summary>Customizações que não aparecem em nenhum dos três locais (só dá para editar no XML).</summary>
    public int UnplacedCount()
    {
        var placed = Enum.GetValues<RibbonPlace>().SelectMany(p => Merge(p).Placed).ToHashSet();
        return Diff.Elements("CustomActions").Elements("CustomAction").Count(a => !placed.Contains(a));
    }

    public static IEnumerable<RibbonNode> Flatten(IEnumerable<RibbonNode> nodes) =>
        nodes.SelectMany(n => Flatten(n.Children).Prepend(n));

    /// <summary>Controles de primeiro nível, na ordem da barra.</summary>
    public static List<RibbonNode> Buttons(IEnumerable<RibbonNode> tabs) =>
        tabs.SelectMany(t => t.Children).SelectMany(g => g.Children).ToList();

    private IEnumerable<string> HiddenIds() =>
        Diff.Elements("CustomActions").Elements("HideCustomAction").Select(h => Attr(h, "Location"));

    /// <summary>Ocultos deste local, mais os que o Id não diz de onde são (comum em solução gerenciada).</summary>
    public List<string> HiddenIds(RibbonPlace place) => HiddenIds()
        .Where(id => id.Contains(Marker(place)) || !Enum.GetValues<RibbonPlace>().Any(p => id.Contains(Marker(p)))).ToList();

    // ── Textos ────────────────────────────────────────────────────────────────

    private string DisplayText(XElement e)
    {
        foreach (var name in new[] { "LabelText", "Title", "ToolTipTitle", "Alt" })
            if (Resolve(Attr(e, name)) is { Length: > 0 } text) return text;
        return Humanize(Attr(e, "Id"));
    }

    private string Resolve(string value)
    {
        if (value.StartsWith(LocPrefix, StringComparison.Ordinal))
        {
            var titles = LocLabel(value[LocPrefix.Length..])?.Descendants("Title").ToList() ?? [];
            return Attr(titles.Find(t => Attr(t, "languagecode") == BaseLanguage.ToString()) ?? titles.FirstOrDefault(), "description");
        }
        return value.StartsWith("$Resources", StringComparison.Ordinal) ? "" : value;
    }

    /// <summary>"Mscrm.HomepageGrid.account.NewRecord" → "New Record", quando o texto não veio no XML.</summary>
    public static string Humanize(string id)
    {
        var last = id.Split('.').LastOrDefault(p => p is not ("Button" or "Controls" or "Group" or "Tab")) ?? id;
        return Regex.Replace(last, "(?<=[a-z])(?=[A-Z])", " ");
    }

    private XElement? LocLabel(string id) =>
        Diff.Elements("LocLabels").Elements("LocLabel").Concat(_full.Descendants("LocLabel")).FirstOrDefault(l => Attr(l, "Id") == id);

    /// <summary>Texto do botão num idioma ("" quando não há tradução).</summary>
    public string GetText(string buttonId, string attribute, int language)
    {
        var value = Attr(MyButton(buttonId), attribute);
        if (!value.StartsWith(LocPrefix, StringComparison.Ordinal)) return language == BaseLanguage ? value : "";
        return Attr(LocLabel(value[LocPrefix.Length..])?.Descendants("Title")
            .FirstOrDefault(t => Attr(t, "languagecode") == language.ToString()), "description");
    }

    /// <summary>Idiomas com algum texto neste botão, o base primeiro.</summary>
    public List<int> Languages(string buttonId) =>
        new[] { "LabelText", "ToolTipTitle", "ToolTipDescription" }
            .Select(a => Attr(MyButton(buttonId), a)).Where(v => v.StartsWith(LocPrefix, StringComparison.Ordinal))
            .SelectMany(v => LocLabel(v[LocPrefix.Length..])?.Descendants("Title") ?? [])
            .Select(t => int.TryParse(Attr(t, "languagecode"), out var l) ? l : BaseLanguage)
            .Append(BaseLanguage).Distinct().OrderBy(l => l != BaseLanguage).ThenBy(l => l).ToList();

    public void SetText(string buttonId, string attribute, int language, string text) => Edit(() =>
    {
        text = text.Trim();
        if (GetText(buttonId, attribute, language) == text) return;
        var button = MyButton(buttonId);
        var value = Attr(button, attribute);
        if (text.Length == 0 && language == BaseLanguage)
        {
            if (attribute == "LabelText") throw new InvalidOperationException("O rótulo no idioma base não pode ficar vazio.");
            button.SetAttributeValue(attribute, null);
            RemoveUnusedLabels([value]);
            return;
        }
        var baseText = GetText(buttonId, attribute, BaseLanguage);
        if (baseText.StartsWith("$Resources", StringComparison.Ordinal)) baseText = ""; // texto padrão: não vale fora do original
        var key = value.StartsWith(LocPrefix, StringComparison.Ordinal) ? value[LocPrefix.Length..] : $"{buttonId}.{attribute}";
        // O Alt acompanha o rótulo. Qualquer outro uso do mesmo texto não pode mudar junto: separa uma cópia.
        var alt = attribute == "LabelText" && Attr(button, "Alt") == value ? button.Attribute("Alt") : null;
        if (MyLabel(key) is { } shared && Diff.Descendants().Attributes().Any(a => a.Value == value && a != alt && a != button.Attribute(attribute)))
        {
            key = UniqueId($"{buttonId}.{attribute}", "");
            var copy = new XElement(shared);
            copy.SetAttributeValue("Id", key);
            shared.AddAfterSelf(copy);
        }
        button.SetAttributeValue(attribute, LocPrefix + key);
        if (alt is not null) alt.Value = LocPrefix + key;
        if (text.Length == 0)
        {
            Title(key, language)?.Remove();
            return;
        }
        // O texto no idioma base precisa existir antes de qualquer tradução.
        if (Title(key, BaseLanguage) is null) SetTitle(key, BaseLanguage, baseText.Length > 0 ? baseText : text);
        SetTitle(key, language, text);
    });

    private XElement? MyLabel(string key) => Diff.Elements("LocLabels").Elements().FirstOrDefault(l => Attr(l, "Id") == key);

    private XElement? Title(string key, int language) =>
        MyLabel(key)?.Descendants("Title").FirstOrDefault(t => Attr(t, "languagecode") == language.ToString());

    private void SetTitle(string key, int language, string text)
    {
        if (Title(key, language) is { } existing) { existing.SetAttributeValue("description", text); return; }
        var label = MyLabel(key);
        if (label is null) Section("LocLabels").Add(label = new XElement("LocLabel", new XAttribute("Id", key), new XElement("Titles")));
        label.Element("Titles")!.Add(new XElement("Title", new XAttribute("description", text), new XAttribute("languagecode", language)));
    }

    private void RemoveUnusedLabels(IEnumerable<string> values)
    {
        foreach (var value in values.Where(v => v.StartsWith(LocPrefix, StringComparison.Ordinal)).Distinct())
            if (!Diff.Descendants().Attributes().Any(a => a.Value == value))
                MyLabel(value[LocPrefix.Length..])?.Remove();
    }

    // ── Botões ────────────────────────────────────────────────────────────────

    private XElement? FindAction(string buttonId) =>
        Diff.Elements("CustomActions").Elements("CustomAction").FirstOrDefault(a => Attr(Definition(a), "Id") == buttonId);

    private XElement MyAction(string buttonId) =>
        FindAction(buttonId) ?? throw new InvalidOperationException("Este item não pode ser editado pela tela. Use o XML.");

    private XElement MyButton(string buttonId) => Definition(MyAction(buttonId))!;

    /// <summary>Tem CustomAction própria no diff. Itens dentro de um menu do diff só mudam pelo XML.</summary>
    public bool CanEdit(string buttonId) => FindAction(buttonId) is not null;

    public void SetIcon(string buttonId, string modernImage) => Edit(() =>
        MyButton(buttonId).SetAttributeValue("ModernImage", modernImage.Trim() is { Length: > 0 } v ? v : null));

    public void SetSequence(string buttonId, int sequence) => Edit(() => WriteSequence(buttonId, sequence));

    private void WriteSequence(string buttonId, int sequence)
    {
        MyAction(buttonId).SetAttributeValue("Sequence", sequence);
        MyButton(buttonId).SetAttributeValue("Sequence", sequence);
    }

    public void SetCommand(string buttonId, string commandId) => Edit(() =>
    {
        if (FindCommand(commandId) is null) throw new InvalidOperationException($"O comando {commandId} não existe neste ribbon.");
        MyButton(buttonId).SetAttributeValue("Command", commandId);
    });

    /// <summary>Cria o botão no fim do grupo, com um comando próprio ainda sem ação. Devolve o Id.</summary>
    public string AddButton(RibbonPlace place, RibbonNode group, string label, string prefix) => Mutate(() =>
    {
        label = label.Trim();
        if (label.Length == 0) throw new InvalidOperationException("Informe o rótulo do botão.");
        var root = UniqueId($"{prefix}.{Table}.{Marker(place).Trim('.')}.{Slug(label)}", ".Button", ".Command");
        var id = root + ".Button";
        var text = $"{LocPrefix}{id}.LabelText";
        Section("CommandDefinitions").Add(new XElement("CommandDefinition", new XAttribute("Id", root + ".Command"),
            new XElement("EnableRules"), new XElement("DisplayRules"), new XElement("Actions")));
        InsertAction(id, group.ControlsId, group.Children.Select(c => c.Sequence).DefaultIfEmpty(0).Max() + 10, new XElement("Button",
            new XAttribute("Id", id), new XAttribute("Command", root + ".Command"), new XAttribute("LabelText", text),
            new XAttribute("Alt", text), new XAttribute("TemplateAlias", Alias(group) ?? "o1")));
        SetTitle(id + ".LabelText", BaseLanguage, label);
        return id;
    });

    /// <summary>Copia um botão (seu ou padrão) para o mesmo grupo, com o mesmo comando. Devolve o Id novo.</summary>
    public string Duplicate(RibbonPlace place, RibbonNode node, string prefix) => Mutate(() =>
    {
        if (node.Kind != "Button") throw new InvalidOperationException("Só dá para duplicar botões simples. Menus, pelo XML.");
        var id = UniqueId($"{prefix}.{Table}.{Marker(place).Trim('.')}.{Slug(node.Label)}", ".Button") + ".Button";
        var copy = new XElement(node.Xml);
        copy.SetAttributeValue("Id", id);
        foreach (var a in copy.Attributes().Where(a => a.Value.StartsWith(LocPrefix, StringComparison.Ordinal)).ToList())
        {
            if (LocLabel(a.Value[LocPrefix.Length..]) is not { } source) continue;
            var label = new XElement(source);
            label.SetAttributeValue("Id", $"{id}.{a.Name.LocalName}");
            Section("LocLabels").Add(label);
            a.Value = $"{LocPrefix}{id}.{a.Name.LocalName}";
        }
        InsertAction(id, node.ControlsId, node.Sequence + 1, copy);
        return id;
    });

    private void InsertAction(string id, string controlsId, int sequence, XElement button)
    {
        button.SetAttributeValue("Sequence", sequence);
        Section("CustomActions").Add(new XElement("CustomAction", new XAttribute("Id", id + ".CustomAction"),
            new XAttribute("Location", controlsId + ChildrenSuffix), new XAttribute("Sequence", sequence),
            new XElement("CommandUIDefinition", button)));
    }

    /// <summary>Exclui o botão, os textos dele e o comando, se mais ninguém usar.</summary>
    public void Delete(string buttonId) => Edit(() =>
    {
        var action = MyAction(buttonId);
        var values = action.Descendants().Attributes().Select(a => a.Value).ToList();
        static IEnumerable<string> Used(XElement e) => CommandAttributes.Select(a => Attr(e, a)).Where(c => c.Length > 0);
        var commands = action.Descendants().SelectMany(Used).ToHashSet();
        action.Remove();
        RemoveUnusedLabels(values);
        commands.ExceptWith(Enum.GetValues<RibbonPlace>().SelectMany(p => Merge(p).Tabs.Descendants())
            .Concat(Diff.Elements("CustomActions").Descendants()).SelectMany(Used));
        Diff.Elements("CommandDefinitions").Elements().Where(c => commands.Contains(Attr(c, "Id"))).Remove();
    });

    public void Hide(string controlId, string prefix) => Edit(() =>
    {
        if (HiddenIds().Contains(controlId)) return;
        Section("CustomActions").Add(new XElement("HideCustomAction",
            new XAttribute("HideActionId", $"{prefix}.{controlId}.Hide"), new XAttribute("Location", controlId)));
    });

    public void Unhide(string controlId) => Edit(() =>
        Diff.Elements("CustomActions").Elements("HideCustomAction").Where(h => Attr(h, "Location") == controlId).Remove());

    /// <summary>
    /// Põe o botão no grupo, antes de beforeId (null = no fim). Só os botões da equipe mudam de
    /// sequência; devolve false se um botão padrão impediu a posição exata.
    /// </summary>
    public bool Move(string buttonId, RibbonNode group, string? beforeId) => Mutate(() =>
    {
        if (buttonId == beforeId) return true; // soltou em cima dele mesmo
        var action = MyAction(buttonId);
        if (!Attr(action, "Location").EndsWith(ChildrenSuffix, StringComparison.Ordinal))
            throw new InvalidOperationException("Este botão substitui um padrão e não pode ser movido.");
        var others = group.Children.Where(c => c.Id != buttonId).ToList();
        var at = beforeId is null ? others.Count : others.FindIndex(c => c.Id == beforeId);
        if (at < 0) return true;

        if (Attr(action, "Location") != group.ControlsId + ChildrenSuffix)
        {
            action.SetAttributeValue("Location", group.ControlsId + ChildrenSuffix);
            if (Alias(group) is { } alias) MyButton(buttonId).SetAttributeValue("TemplateAlias", alias);
        }
        var previous = at > 0 ? others[at - 1].Sequence : 0;
        if (at == others.Count) { WriteSequence(buttonId, previous + 10); return true; }
        var gap = others[at].Sequence - previous;
        if (gap > 1) { WriteSequence(buttonId, previous + gap / 2); return true; }

        // Sem espaço: empurra os próximos que forem da equipe.
        var last = previous + 1;
        WriteSequence(buttonId, last);
        foreach (var o in others.Skip(at).TakeWhile(o => o.Sequence <= last))
        {
            if (!CanEdit(o.Id)) return false;
            WriteSequence(o.Id, ++last);
        }
        return true;
    });

    private static string? Alias(RibbonNode group) =>
        group.Children.Select(c => Attr(c.Xml, "TemplateAlias")).FirstOrDefault(a => a.Length > 0);

    // ── Comandos e regras ─────────────────────────────────────────────────────

    public List<RibbonCommand> Commands() => CustomizationService.ParseCommands(FullXml, DiffXml).Where(c => FindCommand(c.Id) is not null).ToList();

    private XElement? MyCommand(string id) => Diff.Elements("CommandDefinitions").Elements().FirstOrDefault(c => Attr(c, "Id") == id);

    public bool IsMyCommand(string id) => MyCommand(id) is not null;
    public XElement? FindCommand(string id) => MyCommand(id) ?? (_publishedCommands.Contains(id) ? null : _fullCommands.GetValueOrDefault(id));

    public List<string> CommandRules(string commandId, RuleKind kind) =>
        FindCommand(commandId)?.Elements($"{kind}Rules").Elements($"{kind}Rule").Select(r => Attr(r, "Id")).ToList() ?? [];

    public XElement? FindRule(RuleKind kind, string id) =>
        Diff.Elements("RuleDefinitions").SelectMany(RuleElements).FirstOrDefault(r => RuleKey(r) == $"{kind}Rule|{id}")
        ?? (_publishedRules.Contains($"{kind}Rule|{id}") ? null : _fullRules.GetValueOrDefault($"{kind}Rule|{id}"));

    /// <summary>Todas as regras disponíveis, as da equipe primeiro.</summary>
    public List<(string Id, bool Mine, string Steps)> Rules(RuleKind kind)
    {
        var mine = Diff.Elements("RuleDefinitions").SelectMany(RuleElements).Select(r => (Rule: r, Mine: true)).ToList();
        var mineKeys = mine.Select(r => RuleKey(r.Rule)).ToHashSet();
        return mine.Concat(_fullRules.Where(r => !mineKeys.Contains(r.Key) && !_publishedRules.Contains(r.Key)).Select(r => (Rule: r.Value, Mine: false)))
            .Where(x => x.Rule.Name.LocalName == $"{kind}Rule")
            .Select(x => (Id: Attr(x.Rule, "Id"), x.Mine, Steps: string.Join(", ", x.Rule.Elements().Select(s => s.Name.LocalName))))
            .OrderBy(x => !x.Mine).ThenBy(x => x.Id).ToList();
    }

    private XElement EditableCommand(string id) =>
        MyCommand(id) ?? throw new InvalidOperationException("Este comando é padrão. Crie um comando próprio para o botão antes de editar.");

    /// <summary>Copia o comando atual do botão para um próprio, editável. Devolve o Id novo.</summary>
    public string OwnCommand(string buttonId, string prefix) => Mutate(() =>
    {
        var button = MyButton(buttonId);
        var root = buttonId.EndsWith(".Button", StringComparison.Ordinal) ? buttonId[..^".Button".Length] : $"{prefix}.{buttonId}";
        var id = UniqueId(root, ".Command") + ".Command";
        var copy = FindCommand(Attr(button, "Command")) is { } c ? new XElement(c)
            : new XElement("CommandDefinition", new XElement("EnableRules"), new XElement("DisplayRules"), new XElement("Actions"));
        copy.SetAttributeValue("Id", id);
        Section("CommandDefinitions").Add(copy);
        button.SetAttributeValue("Command", id);
        return id;
    });

    public void AddRule(string commandId, RuleKind kind, string ruleId) => Edit(() =>
    {
        if (FindRule(kind, ruleId) is null) throw new InvalidOperationException($"A regra {ruleId} não existe.");
        if (CommandRules(commandId, kind).Contains(ruleId)) throw new InvalidOperationException("O comando já usa esta regra.");
        CommandPart(commandId, $"{kind}Rules").Add(new XElement($"{kind}Rule", new XAttribute("Id", ruleId)));
    });

    /// <summary>Tira a regra do comando. A definição fica, para poder ser usada de novo.</summary>
    public void RemoveRule(string commandId, RuleKind kind, string ruleId) => Edit(() =>
        EditableCommand(commandId).Elements($"{kind}Rules").Elements().Where(r => Attr(r, "Id") == ruleId).Remove());

    /// <summary>Cria a regra com um passo e já a liga ao comando.</summary>
    public void CreateRule(string commandId, RuleKind kind, string ruleId, XElement step) => Edit(() =>
    {
        ruleId = ruleId.Trim();
        if (ruleId.Length == 0) throw new InvalidOperationException("Informe o Id da regra.");
        if (FindRule(kind, ruleId) is not null) throw new InvalidOperationException($"Já existe uma regra {ruleId}.");
        OrderedPart(Section("RuleDefinitions"), ["TabDisplayRules", "DisplayRules", "EnableRules"], $"{kind}Rules")
            .Add(new XElement($"{kind}Rule", new XAttribute("Id", ruleId), step));
        CommandPart(commandId, $"{kind}Rules").Add(new XElement($"{kind}Rule", new XAttribute("Id", ruleId)));
    });

    public RibbonAction? GetAction(string commandId)
    {
        var actions = FindCommand(commandId)?.Element("Actions")?.Elements().ToList() ?? [];
        if (actions.Count == 0) return null;
        var a = actions[0];
        return a.Name.LocalName switch
        {
            "JavaScriptFunction" => new("JavaScript", Attr(a, "FunctionName"), WebResourceName(Attr(a, "Library")),
                a.Elements().Select(p => Attr(p, "Value")).ToList(),
                actions.Count == 1 && Attr(a, "Library").StartsWith("$webresource:", StringComparison.OrdinalIgnoreCase) && a.Elements().All(p => p.Name == "CrmParameter" && p.Attributes().Count() == 1)),
            "Url" => new("URL", "", Attr(a, "Address"), [], actions.Count == 1 && !a.HasElements),
            var other => new(other, "", "", [], false),
        };
    }

    public void SetJavaScript(string commandId, string function, string library, IEnumerable<string> parameters) => Edit(() =>
    {
        if (function.Trim().Length == 0 || library.Trim().Length == 0)
            throw new InvalidOperationException("Informe a função e o web resource.");
        SetAction(commandId, new XElement("JavaScriptFunction",
            new XAttribute("FunctionName", function.Trim()), new XAttribute("Library", Library(library)),
            parameters.Select(p => p.Trim()).Where(p => p.Length > 0).Select(p => new XElement("CrmParameter", new XAttribute("Value", p)))));
    });

    public void SetUrl(string commandId, string address) => Edit(() =>
    {
        if (address.Trim().Length == 0) throw new InvalidOperationException("Informe o endereço.");
        // Só o endereço muda; PassParams, WinMode etc. continuam como estavam.
        var url = EditableCommand(commandId).Element("Actions")?.Element("Url") is { } old ? new XElement(old) : new XElement("Url");
        url.SetAttributeValue("Address", address.Trim());
        SetAction(commandId, url);
    });

    private void SetAction(string commandId, XElement action)
    {
        if (GetAction(commandId) is { Simple: false }) throw new InvalidOperationException("Esta ação tem partes que só o XML mostra. Edite por lá.");
        CommandPart(commandId, "Actions").ReplaceNodes(action);
    }

    public static string Library(string name) => "$webresource:" + WebResourceName(name.Trim());

    public static string WebResourceName(string library) =>
        library.StartsWith("$webresource:", StringComparison.OrdinalIgnoreCase) ? library["$webresource:".Length..] : library;

    /// <summary>Web resources já usados como biblioteca neste ribbon (sugestões).</summary>
    public List<string> Libraries() => Diff.Descendants().Concat(_full.Descendants())
        .Select(e => Attr(e, "Library")).Where(l => l.StartsWith("$webresource:", StringComparison.OrdinalIgnoreCase))
        .Select(WebResourceName).Distinct().Order().ToList();

    // ── XML ───────────────────────────────────────────────────────────────────

    private static string Attr(XElement? e, string name) => (string?)e?.Attribute(name) ?? "";

    private static XElement? Definition(XElement customAction) => customAction.Element("CommandUIDefinition")?.Elements().FirstOrDefault();

    private static int Seq(XElement e) => int.TryParse(Attr(e, "Sequence"), out var s) ? s : 0;

    private static IEnumerable<XElement> Ordered(XElement? parent) =>
        parent?.Elements().Where(e => Attr(e, "Id").Length > 0).OrderBy(Seq) ?? Enumerable.Empty<XElement>();

    private static IEnumerable<XElement> RuleElements(XElement definitions) =>
        definitions.Elements("EnableRules").Elements("EnableRule").Concat(definitions.Elements("DisplayRules").Elements("DisplayRule"));

    private static string RuleKey(XElement r) => $"{r.Name.LocalName}|{Attr(r, "Id")}";

    private static Dictionary<string, XElement> ById(IEnumerable<XElement> elements, Func<XElement, string> key)
    {
        var map = new Dictionary<string, XElement>();
        foreach (var e in elements) if (key(e) is { Length: > 0 } k) map.TryAdd(k, e);
        return map;
    }

    /// <summary>Seção do diff; cria na ordem que o esquema do Dataverse exige.</summary>
    private XElement Section(string name) => OrderedPart(Diff, Sections, name, onlyThis: true);

    private XElement CommandPart(string commandId, string name) =>
        OrderedPart(EditableCommand(commandId), ["EnableRules", "DisplayRules", "Actions"], name);

    private static XElement OrderedPart(XElement parent, string[] order, string name, bool onlyThis = false)
    {
        foreach (var part in onlyThis ? [name] : order)
        {
            if (parent.Element(part) is not null) continue;
            var previous = order.TakeWhile(p => p != part).Reverse().Select(p => parent.Element(p)).FirstOrDefault(p => p is not null);
            if (previous is null) parent.AddFirst(new XElement(part)); else previous.AddAfterSelf(new XElement(part));
        }
        return parent.Element(name)!;
    }

    private string UniqueId(string root, params string[] suffixes)
    {
        var used = Diff.Descendants().Concat(_full.Descendants()).Select(e => Attr(e, "Id")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var n = 1; ; n++)
        {
            var candidate = n == 1 ? root : root + n;
            if (!suffixes.Any(s => used.Contains(candidate + s))) return candidate;
        }
    }

    /// <summary>"Baixar documentação" → "BaixarDocumentacao".</summary>
    private static string Slug(string text)
    {
        var sb = new StringBuilder();
        var upper = true;
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (!char.IsAsciiLetterOrDigit(c)) { upper = true; continue; }
            sb.Append(upper ? char.ToUpperInvariant(c) : c);
            upper = false;
        }
        return sb.Length > 0 ? sb.ToString() : "Botao";
    }
}
