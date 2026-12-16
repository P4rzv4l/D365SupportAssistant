// =============================================================================
//  RibbonSimulator.cs — Diz se um botão aparece na Unified Interface, regra por
//  regra. Só afirma o que o XML permite saber: JavaScript, valores do registro e
//  metadados ficam como "incerto". Supõe desktop, online e administrador.
// =============================================================================

using System.Xml.Linq;

namespace D365Assistant.Core.Services.Tools.Ribbon;

public enum Verdict { Yes, No, Unknown }

public sealed record RuleResult(string Id, RuleKind Kind, Verdict Verdict, string Reason, string? Library = null);
public sealed record SimulationResult(Verdict Verdict, List<RuleResult> Rules);

/// <param name="Selected">Registros selecionados no grid: 0, 1 ou 2 (= dois ou mais).</param>
public sealed record SimulationContext(RibbonPlace Place, int Selected, string Table);

public static class RibbonSimulator
{
    public static SimulationResult Evaluate(RibbonDraft draft, string commandId, SimulationContext ctx)
    {
        if (commandId.Length == 0) return new(Verdict.Yes, []);
        if (draft.FindCommand(commandId) is null)
            return new(Verdict.Unknown, [new(commandId, RuleKind.Enable, Verdict.Unknown, "O comando não veio no ribbon da tabela")]);
        var rules = Enum.GetValues<RuleKind>()
            .SelectMany(k => draft.CommandRules(commandId, k).Select(id => Rule(draft.FindRule(k, id), id, k, ctx))).ToList();
        return new(All(rules.Select(r => r.Verdict)), rules);
    }

    /// <summary>Um controle só aparece se os menus acima dele também aparecem e nada no caminho foi ocultado.</summary>
    /// <param name="path">Da aba até o controle.</param>
    public static SimulationResult Evaluate(RibbonDraft draft, IReadOnlyList<RibbonNode> path, SimulationContext ctx)
    {
        if (path.Any(n => n.Hidden)) return new(Verdict.No, []);
        var results = path.Where(n => n.Kind is not ("Tab" or "Group")).Select(n => Evaluate(draft, n.Command, ctx)).ToList();
        return new(All(results.Select(r => r.Verdict)), results.SelectMany(r => r.Rules).DistinctBy(r => (r.Id, r.Kind)).ToList());
    }

    private static RuleResult Rule(XElement? rule, string id, RuleKind kind, SimulationContext ctx)
    {
        if (rule is null) return new(id, kind, Verdict.Unknown, "A definição desta regra não veio no ribbon");
        var steps = rule.Elements().Select(s => (Result: Step(s, ctx), Xml: s)).ToList();
        if (steps.Count == 0) return new(id, kind, Verdict.Yes, "Regra sem condições");
        var verdict = All(steps.Select(s => s.Result.Verdict));
        // Mostra o passo que decidiu: o que falhou ou, sem falha, o que não dá para saber.
        var decisive = steps.Where(s => s.Result.Verdict == verdict).ToList();
        var library = decisive.SelectMany(s => s.Xml.DescendantsAndSelf("CustomRule")).Select(c => A(c, "Library")).FirstOrDefault(l => l.Length > 0);
        return new(id, kind, verdict, string.Join("; ", decisive.Select(s => s.Result.Reason)),
            library is null ? null : RibbonDraft.WebResourceName(library));
    }

    private static Verdict All(IEnumerable<Verdict> verdicts)
    {
        var list = verdicts.ToList();
        return list.Contains(Verdict.No) ? Verdict.No : list.Contains(Verdict.Unknown) ? Verdict.Unknown : Verdict.Yes;
    }

    private static (Verdict Verdict, string Reason) Step(XElement step, SimulationContext ctx)
    {
        var (verdict, reason) = Raw(step, ctx);
        if (!string.Equals(A(step, "InvertResult"), "true", StringComparison.OrdinalIgnoreCase)) return (verdict, reason);
        return (verdict switch { Verdict.Yes => Verdict.No, Verdict.No => Verdict.Yes, _ => verdict }, "não pode ser: " + reason);
    }

    private static (Verdict, string) Raw(XElement s, SimulationContext ctx)
    {
        var onForm = ctx.Place == RibbonPlace.Form;
        switch (s.Name.LocalName)
        {
            case "SelectionCountRule":
                return SelectionCount(s, ctx);
            case "CustomRule":
                return (Verdict.Unknown, $"função {A(s, "FunctionName")}() em {RibbonDraft.WebResourceName(A(s, "Library"))}");
            case "FormStateRule":
                return (onForm ? Bool(A(s, "State") == "Existing") : Verdict.Unknown, $"formulário no estado {A(s, "State")} (simulado: registro existente)");
            case "CommandClientTypeRule": // a Unified Interface se apresenta como Modern
                return (Bool(A(s, "Type") == "Modern"), $"barra do tipo {A(s, "Type")}");
            case "CrmClientTypeRule":
                return (Bool(A(s, "Type") == "Web"), $"cliente {A(s, "Type")}");
            case "OutlookRenderTypeRule":
                return (Bool(A(s, "Type") == "Web"), $"exibição {A(s, "Type")}");
            case "CrmOutlookClientTypeRule" or "OutlookItemTrackingRule" or "OutlookVersionRule":
                return (Verdict.No, "só no Outlook clássico");
            case "CrmOfflineAccessStateRule":
                return (Bool(A(s, "State") == "Online"), $"conexão {A(s, "State")}");
            case "SkuRule":
                return (Bool(A(s, "Sku") == "Online"), $"edição {A(s, "Sku")}");
            case "HideForTabletExperienceRule":
                return (Verdict.Yes, "não é tablet");
            case "EntityPrivilegeRule":
                return (Verdict.Yes, $"privilégio {A(s, "PrivilegeType")} (administrador tem)");
            case "MiscellaneousPrivilegeRule":
                return (Verdict.Yes, $"privilégio {A(s, "PrivilegeName")} (administrador tem)");
            case "EntityRule":
                return Entity(s, ctx);
            case "ValueRule":
                return (Verdict.Unknown, $"{A(s, "Field")} = {A(s, "Value")} no registro");
            case "OrRule":
                var options = s.Elements("Or").Select(o => o.Elements().Select(x => Step(x, ctx)).ToList()).ToList();
                var results = options.Select(o => All(o.Select(x => x.Verdict))).ToList();
                return (results.Contains(Verdict.Yes) ? Verdict.Yes : results.Contains(Verdict.Unknown) ? Verdict.Unknown : Verdict.No,
                    "uma destas: " + string.Join(" ou ", options.Select(o => string.Join(" e ", o.Select(x => x.Reason)))));
            default:
                return (Verdict.Unknown, $"{s.Name.LocalName} depende do ambiente");
        }
    }

    private static (Verdict, string) SelectionCount(XElement s, SimulationContext ctx)
    {
        var min = int.TryParse(A(s, "Minimum"), out var lo) ? lo : 0;
        int? max = int.TryParse(A(s, "Maximum"), out var hi) ? hi : null;
        var text = max is null ? $"pelo menos {min} selecionado(s)"
            : min == max ? $"exatamente {min} selecionado(s)" : $"de {min} a {max} selecionado(s)";
        if (ctx.Place == RibbonPlace.Form || A(s, "AppliesTo") == "PrimaryEntity") return (Verdict.Unknown, text);
        // "2" quer dizer dois ou mais: estes limites dependem de quantos são.
        if (ctx.Selected >= 2 && (min > 2 || max >= 2)) return (Verdict.Unknown, text);
        return (Bool(ctx.Selected >= min && (max is null || ctx.Selected <= max)), text);
    }

    private static (Verdict, string) Entity(XElement s, SimulationContext ctx)
    {
        var (context, entity) = (A(s, "Context"), A(s, "EntityName"));
        var verdicts = new List<Verdict>();
        if (context.Length > 0)
            verdicts.Add(context switch
            {
                "HomePageGrid" => Bool(ctx.Place == RibbonPlace.Grid),
                "Form" => Bool(ctx.Place == RibbonPlace.Form),
                // Padrão ou associado: o local "subgrid" pode ser qualquer um dos dois.
                _ when context.StartsWith("SubGrid", StringComparison.Ordinal) => ctx.Place == RibbonPlace.SubGrid ? Verdict.Unknown : Verdict.No,
                _ => Verdict.Unknown,
            });
        if (entity.Length > 0)
            // No formulário a tabela é a primária; nos grids, a selecionada.
            verdicts.Add(A(s, "AppliesTo") == (ctx.Place == RibbonPlace.Form ? "PrimaryEntity" : "SelectedEntity")
                ? Bool(string.Equals(entity, ctx.Table, StringComparison.OrdinalIgnoreCase)) : Verdict.Unknown);
        return (verdicts.Count == 0 ? Verdict.Unknown : All(verdicts),
            $"tabela {(entity.Length > 0 ? entity : "qualquer")}{(context.Length > 0 ? $" em {context}" : "")}");
    }

    private static Verdict Bool(bool b) => b ? Verdict.Yes : Verdict.No;
    private static string A(XElement e, string name) => (string?)e.Attribute(name) ?? "";
}
