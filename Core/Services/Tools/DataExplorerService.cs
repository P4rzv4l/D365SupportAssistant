// =============================================================================
//  DataExplorerService.cs — Dados e metadados do Dataverse: explorador de
//  metadados (colunas, relacionamentos, option sets), executor de FetchXML com
//  conversão para OData/Web API e montagem das linhas para importar arquivos.
//  Tudo devolve DataTable: a grade e o export (TabularFile) já sabem mostrar.
// =============================================================================

using System.Data;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using static D365Assistant.Core.Services.Tools.DataverseReader;

namespace D365Assistant.Core.Services.Tools;

/// <summary>Resultado do FetchXML: linhas e se ficou registro de fora.</summary>
/// <summary>Records: os registros crus da Web API (com as anotações), para quem precisa do valor e do rótulo.</summary>
public sealed record FetchRun(DataTable Table, bool More, IReadOnlyList<JsonElement>? Records = null);

public sealed record FetchUrls(string WebApi, string? OData, string? ODataError);

public enum ImportMode { Create, Update, Upsert }

/// <summary>Como achar o registro de um lookup: nome principal ou chave alternativa (atributos).</summary>
public sealed record LookupKey(string Label, string[] Attributes);

public sealed record LookupTarget(string LogicalName, string EntitySet, string PrimaryId, string PrimaryName, List<LookupKey> Keys);

/// <summary>Valor do arquivo resolvido: Property@odata.bind = Path; ou Error.</summary>
public sealed record LookupBind(string Property, string Path, string? Error = null);

public sealed class DataExplorerService(HttpClient http, IExternalAuthService auth)
{
    /// <summary>Teto de registros lidos por execução de FetchXML (paginando de 5000 em 5000).</summary>
    public const int MaxFetchRecords = 50000;

    private readonly DataverseReader _reader = new(http, auth, "DataExplorer");

    // ── Metadados ─────────────────────────────────────────────────────────────

    public async Task<DataTable> ColumnsAsync(string environmentUrl, string logicalName, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var baseUrl = $"{api}/EntityDefinitions(LogicalName='{SafeName(logicalName)}')/Attributes";
        var attrs = await _reader.GetAllAsync(env,
            $"{baseUrl}?$select=LogicalName,SchemaName,DisplayName,AttributeType,RequiredLevel,IsCustomAttribute,IsValidForCreate,IsValidForUpdate,Description,AttributeOf", ct);
        var targets = (await _reader.GetAllAsync(env, $"{baseUrl}/Microsoft.Dynamics.CRM.LookupAttributeMetadata?$select=LogicalName,Targets", ct))
            .ToDictionary(a => Str(a, "LogicalName"), a => a.TryGetProperty("Targets", out var t) && t.ValueKind == JsonValueKind.Array
                ? string.Join(", ", t.EnumerateArray().Select(x => x.GetString())) : "");

        var t = Table("Colunas", "Nome", "Nome lógico", "Nome do esquema", "Tipo", "Obrigatório", "Personalizada", "Cria", "Altera", "Destino (lookup)", "Descrição");
        foreach (var a in attrs
                     .Where(a => !a.TryGetProperty("AttributeOf", out var of) || of.ValueKind == JsonValueKind.Null)
                     .OrderBy(a => Str(a, "LogicalName")))
        {
            var name = Str(a, "LogicalName");
            var required = a.TryGetProperty("RequiredLevel", out var rl) && rl.ValueKind == JsonValueKind.Object ? Str(rl, "Value") : "";
            t.Rows.Add(Label(a, "DisplayName"), name, Str(a, "SchemaName"), Str(a, "AttributeType"),
                required switch { "ApplicationRequired" or "SystemRequired" => "Sim", "Recommended" => "Recomendado", _ => "Não" },
                YesNo(Bool(a, "IsCustomAttribute")), YesNo(Bool(a, "IsValidForCreate")), YesNo(Bool(a, "IsValidForUpdate")),
                targets.GetValueOrDefault(name, ""), Label(a, "Description"));
        }
        return t;
    }

    public async Task<DataTable> RelationshipsAsync(string environmentUrl, string logicalName, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        const string oneToMany = "SchemaName,ReferencedEntity,ReferencedAttribute,ReferencingEntity,ReferencingAttribute";
        using var doc = await _reader.GetJsonAsync(env,
            $"{api}/EntityDefinitions(LogicalName='{SafeName(logicalName)}')?$select=LogicalName" +
            $"&$expand=OneToManyRelationships($select={oneToMany}),ManyToOneRelationships($select={oneToMany})," +
            "ManyToManyRelationships($select=SchemaName,Entity1LogicalName,Entity2LogicalName,IntersectEntityName)", ct);
        var root = doc.RootElement;
        IEnumerable<JsonElement> Items(string prop) =>
            root.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];

        var t = Table("Relacionamentos", "Tipo", "Nome do esquema", "Tabela (1)", "Campo (1)", "Tabela (N)", "Campo (N)");
        foreach (var r in Items("ManyToOneRelationships"))
            t.Rows.Add("N:1", Str(r, "SchemaName"), Str(r, "ReferencedEntity"), Str(r, "ReferencedAttribute"), Str(r, "ReferencingEntity"), Str(r, "ReferencingAttribute"));
        foreach (var r in Items("OneToManyRelationships"))
            t.Rows.Add("1:N", Str(r, "SchemaName"), Str(r, "ReferencedEntity"), Str(r, "ReferencedAttribute"), Str(r, "ReferencingEntity"), Str(r, "ReferencingAttribute"));
        foreach (var r in Items("ManyToManyRelationships"))
            t.Rows.Add("N:N", Str(r, "SchemaName"), Str(r, "Entity1LogicalName"), "", Str(r, "Entity2LogicalName"), $"(tabela de ligação: {Str(r, "IntersectEntityName")})");
        return t;
    }

    public async Task<DataTable> OptionSetsAsync(string environmentUrl, string logicalName, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var baseUrl = $"{api}/EntityDefinitions(LogicalName='{SafeName(logicalName)}')/Attributes";
        var t = Table("Option sets", "Coluna", "Conjunto", "Valor", "Rótulo");
        // Opções só vêm pelo tipo derivado; uma chamada por tipo.
        foreach (var cast in new[] { "PicklistAttributeMetadata", "MultiSelectPicklistAttributeMetadata", "StateAttributeMetadata", "StatusAttributeMetadata" })
            foreach (var a in await _reader.GetAllAsync(env,
                         $"{baseUrl}/Microsoft.Dynamics.CRM.{cast}?$select=LogicalName&$expand=OptionSet($select=Name,IsGlobal,Options)", ct))
            {
                if (!a.TryGetProperty("OptionSet", out var os) || os.ValueKind != JsonValueKind.Object) continue;
                var set = Bool(os, "IsGlobal") ? Str(os, "Name") : "(local)";
                if (os.TryGetProperty("Options", out var opts) && opts.ValueKind == JsonValueKind.Array)
                    foreach (var o in opts.EnumerateArray())
                        t.Rows.Add(Str(a, "LogicalName"), set, (Int(o, "Value") ?? 0).ToString(CultureInfo.InvariantCulture), Label(o, "Label"));
            }
        foreach (var a in await _reader.GetAllAsync(env,
                     $"{baseUrl}/Microsoft.Dynamics.CRM.BooleanAttributeMetadata?$select=LogicalName&$expand=OptionSet($select=TrueOption,FalseOption)", ct))
            if (a.TryGetProperty("OptionSet", out var os) && os.ValueKind == JsonValueKind.Object)
                foreach (var (prop, value) in new[] { ("TrueOption", "1"), ("FalseOption", "0") })
                    if (os.TryGetProperty(prop, out var o) && o.ValueKind == JsonValueKind.Object)
                        t.Rows.Add(Str(a, "LogicalName"), "(sim/não)", value, Label(o, "Label"));
        return t;
    }

    // ── FetchXML ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Roda o FetchXML e devolve as linhas. Sem page/top/aggregate no FetchXML, pagina
    /// pelo paging cookie até <see cref="MaxFetchRecords"/>. formatted: rótulos de
    /// lookup/option set/data no lugar do valor bruto.
    /// </summary>
    public async Task<FetchRun> RunFetchAsync(string environmentUrl, string fetchXml, bool formatted, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var doc = ParseFetch(fetchXml, out var entity);
        var set = await EntitySetAsync(env, api, entity, ct);
        var fetch = doc.Root!;
        var paged = fetch.Attribute("page") is null && fetch.Attribute("top") is null && (string?)fetch.Attribute("aggregate") != "true";

        var records = new List<JsonElement>();
        var more = false;
        for (var page = 1; ; page++)
        {
            if (paged) fetch.SetAttributeValue("page", page);
            using var json = await _reader.GetJsonAsync(env, $"{api}/{set}?fetchXml={Uri.EscapeDataString(fetch.ToString(SaveOptions.DisableFormatting))}", ct,
                "odata.include-annotations=\"*\"");
            records.AddRange(json.RootElement.GetProperty("value").EnumerateArray().Select(e => e.Clone()));
            more = json.RootElement.TryGetProperty("@Microsoft.Dynamics.CRM.morerecords", out var m) && m.ValueKind == JsonValueKind.True;
            if (!paged || !more || records.Count >= MaxFetchRecords) break;
            var cookie = PagingCookie(Str(json.RootElement, "@Microsoft.Dynamics.CRM.fetchxmlpagingcookie"));
            if (cookie is null) fetch.Attribute("paging-cookie")?.Remove();
            else fetch.SetAttributeValue("paging-cookie", cookie);
        }

        var table = RecordsToTable(records, formatted);
        table.TableName = entity;
        return new FetchRun(table, more, records);
    }

    /// <summary>
    /// URLs equivalentes ao FetchXML: Web API (?fetchXml=, sempre funciona) e OData
    /// puro (usa os tipos das colunas; quando não dá, ODataError diz por quê).
    /// </summary>
    public async Task<FetchUrls> ConvertAsync(string environmentUrl, string fetchXml, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        ParseFetch(fetchXml, out var entity);
        var set = await EntitySetAsync(env, api, entity, ct);
        var webApi = $"{api}/{set}?fetchXml={Uri.EscapeDataString(fetchXml.Trim())}";
        var types = (await _reader.GetAllAsync(env, $"{api}/EntityDefinitions(LogicalName='{entity}')/Attributes?$select=LogicalName,AttributeType", ct))
            .ToDictionary(a => Str(a, "LogicalName"), a => Str(a, "AttributeType"));
        try { return new FetchUrls(webApi, $"{api}/{FetchToOData.Convert(fetchXml, set, types)}", null); }
        catch (NotSupportedException ex) { return new FetchUrls(webApi, null, ex.Message); }
    }

    /// <summary>FetchXML básico da tabela, para começar a editar.</summary>
    public static string Template(string logicalName, IEnumerable<string> columns, int top = 50)
    {
        var entity = new XElement("entity", new XAttribute("name", logicalName),
            columns.Select(c => new XElement("attribute", new XAttribute("name", c))),
            new XElement("filter", new XAttribute("type", "and"),
                new XElement("condition", new XAttribute("attribute", "statecode"), new XAttribute("operator", "eq"), new XAttribute("value", "0"))));
        return new XElement("fetch", new XAttribute("top", top), entity).ToString();
    }

    private async Task<string> EntitySetAsync(string env, string api, string entity, CancellationToken ct)
    {
        using var doc = await _reader.GetJsonAsync(env, $"{api}/EntityDefinitions(LogicalName='{entity}')?$select=EntitySetName", ct);
        return Str(doc.RootElement, "EntitySetName") is { Length: > 0 } s ? s : throw new ArgumentException($"A tabela \"{entity}\" não tem entity set na Web API.");
    }

    public static XDocument ParseFetch(string fetchXml, out string entity)
    {
        if (string.IsNullOrWhiteSpace(fetchXml)) throw new ArgumentException("Escreva ou cole um FetchXML.");
        XDocument doc;
        try { doc = XDocument.Parse(fetchXml); }
        catch (System.Xml.XmlException ex) { throw new ArgumentException($"FetchXML inválido: {ex.Message}"); }
        if (doc.Root?.Name.LocalName != "fetch") throw new ArgumentException("O FetchXML precisa começar com <fetch>.");
        entity = SafeName((string?)doc.Root.Element("entity")?.Attribute("name") ?? throw new ArgumentException("FetchXML sem <entity name=\"...\">."));
        return doc;
    }

    /// <summary>A anotação traz &lt;cookie pagingcookie="..."&gt; codificado duas vezes.</summary>
    public static string? PagingCookie(string annotation)
    {
        if (annotation.Length == 0) return null;
        var raw = (string?)XElement.Parse(annotation).Attribute("pagingcookie");
        return raw is null ? null : Uri.UnescapeDataString(Uri.UnescapeDataString(raw));
    }

    /// <summary>
    /// Registros da Web API → tabela. Lookups (_x_value) viram "x"; anotações somem.
    /// formatted: usa o FormattedValue quando houver.
    /// </summary>
    public static DataTable RecordsToTable(IEnumerable<JsonElement> records, bool formatted)
    {
        const string fv = "@OData.Community.Display.V1.FormattedValue";
        var t = new DataTable();
        var rows = new List<Dictionary<string, string>>();
        foreach (var r in records)
        {
            var row = new Dictionary<string, string>();
            foreach (var p in r.EnumerateObject())
            {
                if (p.Name.Contains('@')) continue;
                var col = Regex.Replace(p.Name, "^_(.+)_value$", "$1");
                if (!t.Columns.Contains(col)) t.Columns.Add(col);
                row[col] = formatted && r.TryGetProperty(p.Name + fv, out var f) && f.ValueKind == JsonValueKind.String
                    ? f.GetString() ?? ""
                    : p.Value.ValueKind switch
                    {
                        JsonValueKind.String => p.Value.GetString() ?? "",
                        JsonValueKind.Null or JsonValueKind.Undefined => "",
                        _ => p.Value.GetRawText(),
                    };
            }
            rows.Add(row);
        }
        foreach (var row in rows)
        {
            var dr = t.NewRow();
            foreach (var (k, v) in row) dr[k] = v;
            t.Rows.Add(dr);
        }
        return t;
    }

    // ── Importação ────────────────────────────────────────────────────────────

    /// <summary>Tabela de destino de um lookup, com o nome principal e as chaves alternativas.</summary>
    public async Task<LookupTarget> LookupTargetAsync(string environmentUrl, string logicalName, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        using var doc = await _reader.GetJsonAsync(env,
            $"{api}/EntityDefinitions(LogicalName='{SafeName(logicalName)}')?$select=LogicalName,EntitySetName,PrimaryIdAttribute,PrimaryNameAttribute" +
            "&$expand=Keys($select=LogicalName,DisplayName,KeyAttributes)", ct);
        var e = doc.RootElement;
        var name = Str(e, "PrimaryNameAttribute");
        var keys = new List<LookupKey>();
        if (name.Length > 0) keys.Add(new LookupKey($"Nome ({name})", [name]));
        if (e.TryGetProperty("Keys", out var ks) && ks.ValueKind == JsonValueKind.Array)
            foreach (var k in ks.EnumerateArray())
            {
                var attrs = k.TryGetProperty("KeyAttributes", out var ka) && ka.ValueKind == JsonValueKind.Array
                    ? ka.EnumerateArray().Select(a => a.GetString() ?? "").Where(a => a.Length > 0).ToArray() : [];
                if (attrs.Length == 0) continue;
                var label = Label(k, "DisplayName") is { Length: > 0 } l ? l : Str(k, "LogicalName");
                keys.Add(new LookupKey($"Chave {label} ({string.Join(" | ", attrs)})", attrs));
            }
        return new LookupTarget(Str(e, "LogicalName"), Str(e, "EntitySetName"), Str(e, "PrimaryIdAttribute"), name, keys);
    }

    /// <summary>
    /// Resolve os valores de uma coluna de lookup em registros do destino. GUID casa pelo id;
    /// texto casa pelo nome principal (em cada destino, se o lookup for polimórfico) ou pela
    /// chave alternativa escolhida (vários atributos: valores separados por "|").
    /// Nenhum ou mais de um registro vira erro da linha, nunca um palpite.
    /// </summary>
    public async Task<Dictionary<string, LookupBind>> ResolveLookupAsync(string environmentUrl, string table, FieldInfo field,
        string[]? key, IEnumerable<string> values, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var nav = (await _reader.GetAllAsync(env,
                $"{api}/EntityDefinitions(LogicalName='{SafeName(table)}')/ManyToOneRelationships?$select=ReferencingAttribute,ReferencedEntity,ReferencingEntityNavigationPropertyName", ct))
            .Where(r => string.Equals(Str(r, "ReferencingAttribute"), field.LogicalName, StringComparison.OrdinalIgnoreCase))
            .GroupBy(r => Str(r, "ReferencedEntity"), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => Str(g.First(), "ReferencingEntityNavigationPropertyName"), StringComparer.OrdinalIgnoreCase);
        var targets = new List<LookupTarget>();
        foreach (var t in field.Targets ?? [])
            if (nav.ContainsKey(t)) targets.Add(await LookupTargetAsync(env, t, ct));
        if (targets.Count == 0) throw new InvalidOperationException($"Não achei o relacionamento do lookup {field.Display}.");
        if (key is not null && targets.Count > 1) throw new ArgumentException("Chave alternativa só vale para lookup com um destino.");

        var result = new System.Collections.Concurrent.ConcurrentDictionary<string, LookupBind>(StringComparer.OrdinalIgnoreCase);
        var distinct = values.Select(v => v.Trim()).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);
        await Parallel.ForEachAsync(distinct, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (value, c) =>
        {
            var matches = new List<(LookupTarget T, string Id)>();
            foreach (var t in targets)
            {
                string[] attrs = Guid.TryParse(value, out _) ? [t.PrimaryId] : key ?? [t.PrimaryName];
                string[] parts = attrs.Length == 1 ? [value] : value.Split('|').Select(p => p.Trim()).ToArray();
                if (parts.Length != attrs.Length || attrs.Any(a => a.Length == 0))
                {
                    result[value] = new LookupBind("", "", attrs.Any(a => a.Length == 0)
                        ? $"{t.LogicalName} não tem nome principal: use o GUID."
                        : $"\"{value}\" precisa de {attrs.Length} valores separados por |.");
                    return;
                }
                var fetch = new XElement("fetch", new XAttribute("top", 2),
                    new XElement("entity", new XAttribute("name", t.LogicalName),
                        new XElement("attribute", new XAttribute("name", t.PrimaryId)),
                        new XElement("filter", attrs.Select((a, i) => new XElement("condition",
                            new XAttribute("attribute", a), new XAttribute("operator", "eq"), new XAttribute("value", parts[i]))))));
                using var doc = await _reader.GetJsonAsync(env, $"{api}/{t.EntitySet}?fetchXml={Uri.EscapeDataString(fetch.ToString(SaveOptions.DisableFormatting))}", c);
                foreach (var r in doc.RootElement.GetProperty("value").EnumerateArray()) matches.Add((t, Str(r, t.PrimaryId)));
            }
            result[value] = matches.Count switch
            {
                0 => new LookupBind("", "", $"\"{value}\" não encontrado em {string.Join("/", targets.Select(t => t.LogicalName))}."),
                1 => new LookupBind(nav[matches[0].T.LogicalName], $"{api}/{matches[0].T.EntitySet}({matches[0].Id})"),
                _ => new LookupBind("", "", $"\"{value}\" é ambíguo: mais de um registro com esse valor."),
            };
        });
        return new Dictionary<string, LookupBind>(result, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Linhas do arquivo → corpos JSON, pelo mapeamento coluna do arquivo → campo.
    /// Célula vazia não mexe no campo. Option set aceita o número ou o rótulo.
    /// Update/Upsert precisam da coluna com o GUID do registro. Lookups vêm resolvidos em
    /// lookups (coluna do arquivo → valor → bind), de ResolveLookupAsync.
    /// </summary>
    public static (List<(int Row, Guid Id, JsonObject Body)> Ok, List<(int Row, string Error)> Errors) BuildImport(
        DataTable file, IReadOnlyList<(string Column, FieldInfo Field)> map, string? idColumn, ImportMode mode, string primaryId,
        IReadOnlyDictionary<string, Dictionary<string, LookupBind>>? lookups = null)
    {
        if (map.Count == 0) throw new ArgumentException("Mapeie pelo menos uma coluna do arquivo para um campo.");
        if (mode != ImportMode.Create && string.IsNullOrEmpty(idColumn))
            throw new ArgumentException("Para atualizar, escolha a coluna do arquivo com o ID (GUID) do registro.");

        var ok = new List<(int, Guid, JsonObject)>();
        var errors = new List<(int, string)>();
        for (var i = 0; i < file.Rows.Count; i++)
        {
            var r = file.Rows[i];
            var line = i + 2; // linha 1 é o cabeçalho, como no Excel
            try
            {
                var id = Guid.Empty;
                if (idColumn is { Length: > 0 })
                {
                    var raw = r[idColumn]?.ToString()?.Trim() ?? "";
                    if (!Guid.TryParse(raw, out id) && (mode != ImportMode.Create || raw.Length > 0))
                        throw new FormatException($"ID \"{raw}\" não é um GUID.");
                }
                var body = new JsonObject();
                foreach (var (col, f) in map)
                {
                    var text = r[col]?.ToString() ?? "";
                    if (text.Trim().Length == 0) continue;
                    if (lookups is not null && lookups.TryGetValue(col, out var binds))
                    {
                        var b = binds.GetValueOrDefault(text.Trim()) ?? throw new FormatException($"\"{text.Trim()}\" não foi resolvido.");
                        if (b.Error is not null) throw new FormatException(b.Error);
                        body[$"{b.Property}@odata.bind"] = b.Path;
                        continue;
                    }
                    body[f.LogicalName] = ImportValue(f, text);
                }
                if (body.Count == 0) { errors.Add((line, "Linha sem nenhum valor nas colunas mapeadas.")); continue; }
                // Criar com ID do arquivo: o Dataverse aceita o GUID no corpo.
                if (mode == ImportMode.Create && id != Guid.Empty) body[primaryId] = id.ToString();
                ok.Add((line, mode == ImportMode.Create ? Guid.Empty : id, body));
            }
            catch (Exception ex) when (ex is FormatException or NotSupportedException)
            {
                errors.Add((line, ex.Message));
            }
        }
        return (ok, errors);
    }

    private static JsonNode? ImportValue(FieldInfo f, string text)
    {
        var s = text.Trim();
        if (f.Type is "Picklist" or "State" or "Status" && !int.TryParse(s, out _) && f.Options is { } opts)
        {
            var o = opts.FirstOrDefault(o => string.Equals(o.Label, s, StringComparison.CurrentCultureIgnoreCase))
                    ?? throw new FormatException($"\"{s}\" não é uma opção de {f.Display}.");
            return JsonValue.Create(o.Value);
        }
        if (f.Type == "Boolean" && f.Options is { } b && b.FirstOrDefault(o => string.Equals(o.Label, s, StringComparison.CurrentCultureIgnoreCase)) is { } bo)
            return JsonValue.Create(bo.Value == 1);
        // Excel/CSV podem vir com vírgula (pt-BR) ou ponto (invariante): tenta os dois.
        try { return BulkUpdateService.ToJson(f, text); }
        catch (FormatException) { return BulkUpdateService.ToJson(f, text, fromBackup: true); }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>Nome lógico vai na URL: só letras, números e _ (evita injeção na rota).</summary>
    private static string SafeName(string name) =>
        Regex.IsMatch(name, "^[A-Za-z0-9_]+$") ? name.ToLowerInvariant() : throw new ArgumentException($"Nome de tabela inválido: \"{name}\".");

    private static string YesNo(bool b) => b ? "Sim" : "Não";

    private static DataTable Table(string name, params string[] columns)
    {
        var t = new DataTable(name);
        foreach (var c in columns) t.Columns.Add(c);
        return t;
    }
}

/// <summary>
/// FetchXML → query OData da Web API. Cobre colunas, filtros (and/or aninhados),
/// operadores comuns e de data, ordem e top. link-entity e agregação não têm
/// equivalente direto: para esses, use a URL com ?fetchXml=.
/// </summary>
public static class FetchToOData
{
    private static readonly Dictionary<string, string> Compare = new()
    {
        ["eq"] = "eq", ["ne"] = "ne", ["neq"] = "ne", ["gt"] = "gt", ["ge"] = "ge", ["lt"] = "lt", ["le"] = "le",
    };

    // Operadores que viram funções Microsoft.Dynamics.CRM.*; o nome sai do próprio operador.
    private static readonly HashSet<string> Functions =
    [
        "today", "yesterday", "tomorrow", "last-seven-days", "next-seven-days",
        "last-week", "this-week", "next-week", "last-month", "this-month", "next-month",
        "last-year", "this-year", "next-year", "last-fiscal-year", "this-fiscal-year", "next-fiscal-year",
        "last-x-hours", "last-x-days", "last-x-weeks", "last-x-months", "last-x-years",
        "next-x-hours", "next-x-days", "next-x-weeks", "next-x-months", "next-x-years",
        "older-x-minutes", "older-x-hours", "older-x-days", "older-x-weeks", "older-x-months", "older-x-years",
        "on", "on-or-before", "on-or-after", "between", "not-between", "in", "not-in",
        "eq-userid", "ne-userid", "eq-businessid", "ne-businessid", "eq-userteams", "eq-useroruserteams",
        "above", "under", "eq-or-above", "eq-or-under", "not-under", "contain-values", "not-contain-values",
    ];

    private static readonly Dictionary<string, string> FunctionNames = new()
    {
        ["eq-userid"] = "EqualUserId", ["ne-userid"] = "NotEqualUserId", ["eq-businessid"] = "EqualBusinessId",
        ["ne-businessid"] = "NotEqualBusinessId", ["eq-userteams"] = "EqualUserTeams", ["eq-useroruserteams"] = "EqualUserOrUserTeams",
        ["eq-or-above"] = "AboveOrEqual", ["eq-or-under"] = "UnderOrEqual", ["contain-values"] = "ContainValues",
        ["not-contain-values"] = "DoesNotContainValues",
    };

    private static readonly HashSet<string> Quoted = ["String", "Memo", "EntityName", "Virtual"];
    private static readonly HashSet<string> Lookups = ["Lookup", "Customer", "Owner"];

    /// <param name="types">Nome lógico → AttributeType (para saber o que é lookup e o que vai entre aspas).</param>
    public static string Convert(string fetchXml, string entitySet, IReadOnlyDictionary<string, string> types)
    {
        var doc = DataExplorerService.ParseFetch(fetchXml, out _);
        var fetch = doc.Root!;
        var entity = fetch.Element("entity")!;
        if ((string?)fetch.Attribute("aggregate") == "true")
            throw new NotSupportedException("FetchXML com agregação não tem equivalente em OData simples; use a URL com fetchXml.");
        if (entity.Elements("link-entity").Any())
            throw new NotSupportedException("link-entity (join) não é convertido para OData; use a URL com fetchXml.");

        string Name(string attr) => types.TryGetValue(attr, out var t) && Lookups.Contains(t) ? $"_{attr}_value" : attr;

        var parts = new List<string>();
        if (entity.Element("all-attributes") is null && entity.Elements("attribute").Any())
            parts.Add("$select=" + string.Join(",", entity.Elements("attribute").Select(a => Name(Attr(a, "name")))));
        var filters = entity.Elements("filter").Select(f => Filter(f, Name, types)).Where(f => f.Length > 0).ToList();
        if (filters.Count > 0) parts.Add("$filter=" + string.Join(" and ", filters.Count > 1 ? filters.Select(f => $"({f})") : filters));
        var orders = entity.Elements("order").Select(o =>
        {
            if (o.Attribute("alias") is not null) throw new NotSupportedException("order por alias não é convertido.");
            return Name(Attr(o, "attribute")) + ((string?)o.Attribute("descending") == "true" ? " desc" : "");
        }).ToList();
        if (orders.Count > 0) parts.Add("$orderby=" + string.Join(",", orders));
        var top = (string?)fetch.Attribute("top") ?? (fetch.Attribute("page") is null ? (string?)fetch.Attribute("count") : null);
        if (top is not null) parts.Add("$top=" + top);
        return parts.Count == 0 ? entitySet : $"{entitySet}?{string.Join("&", parts)}";
    }

    private static string Filter(XElement f, Func<string, string> name, IReadOnlyDictionary<string, string> types)
    {
        var join = (string?)f.Attribute("type") == "or" ? " or " : " and ";
        var parts = f.Elements().Select(e => e.Name.LocalName switch
        {
            "condition" => Condition(e, name, types),
            "filter" => Filter(e, name, types) is { Length: > 0 } inner ? $"({inner})" : "",
            var other => throw new NotSupportedException($"<{other}> dentro de filtro não é convertido."),
        }).Where(p => p.Length > 0).ToList();
        return string.Join(join, parts);
    }

    private static string Condition(XElement c, Func<string, string> name, IReadOnlyDictionary<string, string> types)
    {
        if (c.Attribute("entityname") is not null) throw new NotSupportedException("Condição em tabela ligada (entityname) não é convertida.");
        var attr = Attr(c, "attribute");
        var op = Attr(c, "operator");
        var value = (string?)c.Attribute("value");
        var values = c.Elements("value").Select(v => v.Value).ToList();
        var type = types.GetValueOrDefault(attr);
        var n = name(attr);

        if (Compare.TryGetValue(op, out var cmp)) return $"{n} {cmp} {Literal(value ?? "", type)}";
        switch (op)
        {
            case "null": return $"{n} eq null";
            case "not-null": return $"{n} ne null";
            case "like": return Like(n, value ?? "");
            case "not-like": return $"not {Like(n, value ?? "")}";
            case "begins-with": return $"startswith({n},{Quote(Unescape(value ?? ""))})";
            case "not-begin-with": return $"not startswith({n},{Quote(Unescape(value ?? ""))})";
            case "ends-with": return $"endswith({n},{Quote(Unescape(value ?? ""))})";
            case "not-end-with": return $"not endswith({n},{Quote(Unescape(value ?? ""))})";
        }
        if (!Functions.Contains(op)) throw new NotSupportedException($"Operador \"{op}\" não tem conversão para OData.");

        var fn = FunctionNames.GetValueOrDefault(op)
                 ?? (op.StartsWith("older-x-") ? "OlderThanX" + Pascal(op["older-x-".Length..]) : Pascal(op));
        var args = $"PropertyName='{attr}'";
        if (values.Count > 0 || op is "in" or "not-in" or "between" or "not-between" or "contain-values" or "not-contain-values")
            args += $",PropertyValues=[{string.Join(",", (values.Count > 0 ? values : [value ?? ""]).Select(Quote))}]";
        else if (value is not null)
            args += $",PropertyValue={(op.Contains("-x-") && int.TryParse(value, out _) ? value : Quote(value))}"; // last-x-days etc. recebem número
        return $"Microsoft.Dynamics.CRM.{fn}({args})";
    }

    /// <summary>like do FetchXML: %x% → contains, x% → startswith, %x → endswith, sem % → eq.</summary>
    private static string Like(string n, string pattern)
    {
        var starts = pattern.StartsWith('%');
        var ends = pattern.EndsWith('%') && !pattern.EndsWith("[%]");
        var core = starts ? pattern[1..] : pattern;
        if (ends && core.EndsWith('%')) core = core[..^1];
        if (Regex.IsMatch(Regex.Replace(core, @"\[.\]", ""), @"[%_\[]"))
            throw new NotSupportedException($"O like \"{pattern}\" tem curinga no meio; OData não tem equivalente.");
        var v = Quote(Unescape(core));
        return (starts, ends) switch
        {
            (true, true) => $"contains({n},{v})",
            (false, true) => $"startswith({n},{v})",
            (true, false) => $"endswith({n},{v})",
            _ => $"{n} eq {v}",
        };
    }

    /// <summary>No like do FetchXML, [_] [%] [[] são o caractere literal.</summary>
    private static string Unescape(string v) => Regex.Replace(v, @"\[(.)\]", "$1");

    private static string Literal(string value, string? type)
    {
        if (type is not null && Quoted.Contains(type)) return Quote(value);
        if (type == "Boolean") return value is "1" or "true" ? "true" : "false";
        if (type is not null) return value; // número, option set, GUID, data: sem aspas
        // Tipo desconhecido: número/GUID/booleano sem aspas, o resto como texto.
        return Guid.TryParse(value, out _) || decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _) || value is "true" or "false"
            ? value : Quote(value);
    }

    private static string Quote(string v) => $"'{v.Replace("'", "''")}'";

    private static string Pascal(string op) =>
        string.Concat(op.Split('-').Select(p => p.Length == 0 ? "" : char.ToUpperInvariant(p[0]) + p[1..]));

    private static string Attr(XElement e, string name) =>
        (string?)e.Attribute(name) ?? throw new ArgumentException($"<{e.Name.LocalName}> sem o atributo \"{name}\".");
}
