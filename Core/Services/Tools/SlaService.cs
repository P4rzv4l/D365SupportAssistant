// =============================================================================
//  SlaService.cs — Lista os SLAs de um ambiente e detalha os itens de um SLA
//  (port de list_sla.py): prazos de aviso/falha, condições, KPI, horário
//  comercial, pausa e ação ao finalizar.
//
//  Sem $select nos itens de propósito: colunas msdyn_* só existem com o
//  Customer Service instalado, e pedir uma coluna inexistente dá erro 400.
// =============================================================================

using System.Net.Http;
using System.Xml.Linq;
using static D365Assistant.Core.Services.Tools.DataverseReader;

namespace D365Assistant.Core.Services.Tools;

public sealed record SlaSummary(Guid Id, string Name, string Entity, bool IsDefault, bool IsActive)
{
    public string Display => $"{Name}{(IsDefault ? "  (padrão)" : "")}{(IsActive ? "" : "  [inativo]")}" +
                             (string.IsNullOrEmpty(Entity) ? "" : $"  · {Entity}");
}

public sealed record SlaItemInfo(
    int Sequence, string Name, string Warn, string Failure,
    string ApplicableWhen, string SuccessWhen,
    string Kpi, string BusinessHours, string Pause, string Action,
    string ApplicableWhenXml, string SuccessXml)
{
    public string Deadlines => $"aviso {Warn} · falha {Failure}";
}

public sealed class SlaService(HttpClient http, IExternalAuthService auth)
{
    private readonly DataverseReader _reader = new(http, auth, "Sla");

    public async Task<List<SlaSummary>> ListSlasAsync(string environmentUrl, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var slas = await _reader.GetAllAsync(env, $"{api}/slas?$orderby=name asc", ct);
        return slas
            .Select(s => new SlaSummary(
                Guid.TryParse(Str(s, "slaid"), out var id) ? id : Guid.Empty,
                Str(s, "name"),
                Formatted(s, "objecttypecode") is { Length: > 0 } f ? f : Str(s, "objecttypecode"),
                Bool(s, "isdefault"),
                Int(s, "statecode") == 1)) // SLA: 0 = rascunho, 1 = ativo
            .Where(s => s.Id != Guid.Empty)
            .ToList();
    }

    public async Task<List<SlaItemInfo>> GetItemsAsync(string environmentUrl, Guid slaId, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        // slaId é Guid: seguro para compor o filtro.
        var url = $"{api}/slaitems?$filter=_slaid_value eq {slaId}&$orderby=sequencenumber asc";
        var items = await _reader.GetAllAsync(env, url, ct);
        return items.Select(i =>
        {
            var applicable = Str(i, "applicablewhenxml");
            var success = Str(i, "successconditionsxml");
            var pause = Bool(i, "allowpauseresume")
                ? (Bool(i, "msdyn_advancedpauseconfiguration") ? "Sim (avançada)" : "Sim")
                : "Não";
            var action = Formatted(i, "_workflowid_value") is { Length: > 0 } wf ? wf : Str(i, "actionflowuniquename");
            return new SlaItemInfo(
                Int(i, "sequencenumber") ?? 0,
                Str(i, "name"),
                MinutesToText(Int(i, "warnafter")),
                MinutesToText(Int(i, "failureafter")),
                SummarizeFetchXml(applicable),
                SummarizeFetchXml(success),
                Formatted(i, "_msdyn_slakpiid_value"),
                Formatted(i, "_businesshoursid_value"),
                pause,
                action,
                applicable,
                success);
        }).ToList();
    }

    /// <summary>Prazo em minutos → texto curto ("2 dia(s)", "4h", "90 min").</summary>
    public static string MinutesToText(int? minutes) => minutes switch
    {
        null => "—",
        >= 1440 when minutes % 1440 == 0 => $"{minutes / 1440} dia(s)",
        >= 60 when minutes % 60 == 0 => $"{minutes / 60}h",
        _ => $"{minutes} min",
    };

    /// <summary>
    /// Resume as condições de um FetchXML/filtro: "statecode eq 0 · prioritycode in 1, 2".
    /// XML inválido não derruba a tela: vira "(configurado)".
    /// </summary>
    public static string SummarizeFetchXml(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return "(não configurado)";
        try
        {
            var conditions = XDocument.Parse(xml).Descendants()
                .Where(e => e.Name.LocalName == "condition")
                .Select(c =>
                {
                    var values = c.Elements().Where(v => v.Name.LocalName == "value").Select(v => v.Value).ToList();
                    var value = (string?)c.Attribute("value") ?? string.Join(", ", values);
                    var entity = (string?)c.Attribute("entityname");
                    var attr = (entity is null ? "" : entity + ".") + (string?)c.Attribute("attribute");
                    return $"{attr} {(string?)c.Attribute("operator")} {value}".Trim();
                })
                .ToList();
            return conditions.Count == 0 ? "(configurado, sem condições)" : string.Join(" · ", conditions);
        }
        catch (System.Xml.XmlException)
        {
            return "(configurado)";
        }
    }
}
