// =============================================================================
//  ConfigCopyService.cs — Copia registros de configuração (parâmetros, filas,
//  modelos...) de um ambiente para outro, mantendo o mesmo GUID: compara origem
//  e destino campo a campo e grava só o que é novo ou diferente.
//  Novo → POST com o GUID da origem; diferente → PATCH. Lookups para usuário,
//  equipe, BU, organização e moeda ficam de fora (os GUIDs mudam entre ambientes).
// =============================================================================

using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using static D365Assistant.Core.Services.Tools.DataverseReader;

namespace D365Assistant.Core.Services.Tools;

/// <summary>Coluna copiável. Nav: tabela referenciada → navigation property (só lookups).</summary>
public sealed record CopyColumn(string LogicalName, string Type, bool CanCreate, bool CanUpdate, IReadOnlyDictionary<string, string>? Nav = null)
{
    public bool IsLookup => Nav is not null;
}

public sealed record CopyTable(string LogicalName, string EntitySet, string PrimaryId, string PrimaryName,
    IReadOnlyList<CopyColumn> Columns, IReadOnlyDictionary<string, string> EntitySets);

/// <summary>Um registro da origem e como ele está no destino. Status: Novo / Diferente / Igual.</summary>
public sealed record CopyRow(Guid Id, string Name, string Status, string Detail, JsonElement Source);

public sealed record CopyResult(int Ok, List<string> Errors);

public sealed class ConfigCopyService(HttpClient http, IExternalAuthService auth)
{
    private readonly DataverseReader _reader = new(http, auth, "ConfigCopy");

    // Lookups e lookuplogicalname (lookup polimórfico) vêm como anotação.
    private const string PreferAll = "odata.maxpagesize=500,odata.include-annotations=\"*\"";

    // GUIDs que mudam de um ambiente para outro: o destino usa o padrão dele.
    private static readonly HashSet<string> SkipTargets = ["systemuser", "team", "businessunit", "organization", "transactioncurrency"];
    private static readonly HashSet<string> SkipTypes = ["Virtual", "CalendarRules", "ManagedProperty", "PartyList", "Owner", "Uniqueidentifier"];
    private static readonly HashSet<string> SkipColumns = ["timezoneruleversionnumber", "utcconversiontimezonecode", "importsequencenumber", "overriddencreatedon"];

    /// <summary>Tabelas mais usadas como configuração, com um filtro padrão sugerido.</summary>
    public static readonly (string Label, string Table, string Filter)[] Presets =
    [
        ("Filas", "queue", "queueviewtype eq 0"), // só públicas: as privadas são as filas automáticas de usuário/equipe
        ("Modelos de email", "template", "ispersonal eq false"),
        ("Modelos Word/Excel", "documenttemplate", ""),
        ("Assuntos", "subject", ""),
        ("Variáveis de ambiente", "environmentvariablevalue", ""),
    ];

    public async Task<CopyTable> GetTableAsync(string environmentUrl, string logicalName, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        logicalName = logicalName.Trim().ToLowerInvariant();
        using var def = await _reader.GetJsonAsync(env,
            $"{api}/EntityDefinitions(LogicalName='{Uri.EscapeDataString(logicalName)}')?$select=EntitySetName,PrimaryIdAttribute,PrimaryNameAttribute", ct);
        var attrs = await _reader.GetAllAsync(env,
            $"{api}/EntityDefinitions(LogicalName='{logicalName}')/Attributes?$select=LogicalName,AttributeType,IsValidForCreate,IsValidForUpdate,AttributeOf", ct);
        var rels = await _reader.GetAllAsync(env,
            $"{api}/EntityDefinitions(LogicalName='{logicalName}')/ManyToOneRelationships?$select=ReferencingAttribute,ReferencedEntity,ReferencingEntityNavigationPropertyName", ct);
        var sets = (await _reader.GetAllAsync(env, $"{api}/EntityDefinitions?$select=LogicalName,EntitySetName", ct))
            .Where(e => Str(e, "EntitySetName").Length > 0)
            .ToDictionary(e => Str(e, "LogicalName"), e => Str(e, "EntitySetName"));

        var primaryId = Str(def.RootElement, "PrimaryIdAttribute");
        return new CopyTable(logicalName, Str(def.RootElement, "EntitySetName"), primaryId, Str(def.RootElement, "PrimaryNameAttribute"),
            BuildColumns(attrs, rels, primaryId), sets);
    }

    /// <summary>Colunas graváveis, sem calculadas, dono e lookups para registros que mudam de GUID.</summary>
    public static List<CopyColumn> BuildColumns(IEnumerable<JsonElement> attrs, IEnumerable<JsonElement> rels, string primaryId)
    {
        var nav = rels
            .Where(r => !SkipTargets.Contains(Str(r, "ReferencedEntity")))
            .GroupBy(r => Str(r, "ReferencingAttribute"))
            .ToDictionary(g => g.Key, g => (IReadOnlyDictionary<string, string>)g
                .GroupBy(r => Str(r, "ReferencedEntity")).ToDictionary(x => x.Key, x => Str(x.First(), "ReferencingEntityNavigationPropertyName")));
        var cols = new List<CopyColumn>();
        foreach (var a in attrs)
        {
            var name = Str(a, "LogicalName");
            var type = Str(a, "AttributeType");
            var (create, update) = (Bool(a, "IsValidForCreate"), Bool(a, "IsValidForUpdate"));
            if (name == primaryId || SkipColumns.Contains(name) || SkipTypes.Contains(type) || (!create && !update)) continue;
            if (a.TryGetProperty("AttributeOf", out var of) && of.ValueKind == JsonValueKind.String) continue;
            if (type is "Lookup" or "Customer")
            {
                if (nav.TryGetValue(name, out var n)) cols.Add(new CopyColumn(name, type, create, update, n));
                continue; // lookup só para tabelas puladas (usuário, BU...): fica de fora
            }
            cols.Add(new CopyColumn(name, type, create, update));
        }
        return cols.OrderBy(c => c.LogicalName).ToList();
    }

    /// <summary>Lê a origem (com o filtro OData opcional) e o destino, e classifica cada registro.</summary>
    public async Task<List<CopyRow>> CompareAsync(string sourceUrl, string targetUrl, CopyTable t, string? filter,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        progress?.Report($"Lendo {t.LogicalName} na origem...");
        var src = await ReadAsync(sourceUrl, t, filter, ct);
        progress?.Report($"Lendo {t.LogicalName} no destino...");
        // shortcut: lê a tabela de destino com o mesmo filtro; serve para tabelas de configuração (pequenas).
        var dst = (await ReadAsync(targetUrl, t, filter, ct)).ToDictionary(r => Str(r, t.PrimaryId), StringComparer.OrdinalIgnoreCase);
        var rows = new List<CopyRow>();
        foreach (var s in src)
        {
            var id = Guid.Parse(Str(s, t.PrimaryId));
            var name = Str(s, t.PrimaryName) is { Length: > 0 } n ? n : id.ToString();
            if (!dst.TryGetValue(id.ToString(), out var d))
            {
                rows.Add(new CopyRow(id, name, "Novo", "Não existe no destino", s));
                continue;
            }
            var diff = Diff(t, s, d);
            rows.Add(new CopyRow(id, name, diff.Count == 0 ? "Igual" : "Diferente", string.Join(", ", diff), s));
        }
        return rows.OrderBy(r => r.Status == "Igual").ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private async Task<List<JsonElement>> ReadAsync(string url, CopyTable t, string? filter, CancellationToken ct)
    {
        var (env, api) = ParseEnvironment(url);
        var select = string.Join(",", t.Columns.Select(c => c.LogicalName).Prepend(t.PrimaryId).Append(t.PrimaryName).Where(c => c.Length > 0).Distinct());
        var q = $"{api}/{t.EntitySet}?$select={select}";
        if (!string.IsNullOrWhiteSpace(filter)) q += "&$filter=" + Uri.EscapeDataString(filter.Trim());
        return await _reader.GetAllAsync(env, q, ct, PreferAll);
    }

    /// <summary>Colunas (com update permitido) cujo valor muda entre origem e destino.</summary>
    public static List<string> Diff(CopyTable t, JsonElement src, JsonElement dst) =>
        t.Columns.Where(c => c.CanUpdate && Value(c, src) != Value(c, dst)).Select(c => c.LogicalName).ToList();

    private static string Value(CopyColumn c, JsonElement e) =>
        c.IsLookup ? Str(e, $"_{c.LogicalName}_value").ToLowerInvariant()
        : e.TryGetProperty(c.LogicalName, out var v) && v.ValueKind != JsonValueKind.Null ? v.GetRawText() : "";

    /// <summary>Corpo do POST (create) ou PATCH (update) com os valores da origem.</summary>
    public static JsonObject Payload(CopyTable t, JsonElement src, bool create)
    {
        var body = new JsonObject();
        if (create) body[t.PrimaryId] = Str(src, t.PrimaryId);
        foreach (var c in t.Columns.Where(c => create ? c.CanCreate : c.CanUpdate))
        {
            if (!c.IsLookup)
            {
                body[c.LogicalName] = src.TryGetProperty(c.LogicalName, out var v) ? JsonNode.Parse(v.GetRawText()) : null;
                continue;
            }
            var id = Str(src, $"_{c.LogicalName}_value");
            var target = Str(src, $"_{c.LogicalName}_value@Microsoft.Dynamics.CRM.lookuplogicalname");
            var nav = c.Nav!.TryGetValue(target, out var n) ? n : c.Nav!.Values.First();
            if (id.Length == 0)
            {
                if (!create) body[nav + "@odata.bind"] = null; // limpa no destino
                continue;
            }
            if (target.Length == 0) target = c.Nav!.Keys.First();
            if (!c.Nav!.ContainsKey(target) || !t.EntitySets.TryGetValue(target, out var set)) continue; // alvo pulado (ex.: owner)
            body[nav + "@odata.bind"] = $"/{set}({id})";
        }
        return body;
    }

    /// <summary>
    /// Grava as linhas Novo/Diferente no destino. Quem falha tenta de novo no fim uma vez:
    /// resolve lookup para um registro da mesma cópia que ainda não tinha sido criado.
    /// </summary>
    public async Task<CopyResult> CopyAsync(string targetUrl, CopyTable t, IEnumerable<CopyRow> rows,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(targetUrl);
        var pending = rows.Where(r => r.Status != "Igual").ToList();
        var total = pending.Count;
        var ok = 0;
        var errors = new Dictionary<Guid, string>();
        for (var pass = 0; pass < 2 && pending.Count > 0; pass++)
        {
            var failed = new List<CopyRow>();
            foreach (var r in pending)
            {
                progress?.Report($"Gravando {ok + 1} de {total}: {r.Name}");
                try
                {
                    var create = r.Status == "Novo";
                    var json = Payload(t, r.Source, create).ToJsonString();
                    if (create) await _reader.SendJsonAsync(env, HttpMethod.Post, $"{api}/{t.EntitySet}", json, ct);
                    else await _reader.SendJsonAsync(env, HttpMethod.Patch, $"{api}/{t.EntitySet}({r.Id})", json, ct);
                    ok++;
                    errors.Remove(r.Id);
                }
                catch (HttpRequestException ex)
                {
                    errors[r.Id] = $"{r.Name}: {ex.Message}";
                    failed.Add(r);
                }
            }
            pending = failed;
        }
        return new CopyResult(ok, errors.Values.ToList());
    }
}
