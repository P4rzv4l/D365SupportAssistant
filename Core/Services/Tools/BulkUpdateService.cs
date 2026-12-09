// =============================================================================
//  BulkUpdateService.cs — Edição em massa de registros (evolução do
//  remove_duplicados_crm.py): soluções → tabelas → campos, filtro em FetchXML,
//  prévia e envio em lotes de 100 via $batch com retry em 401/429/5xx.
// =============================================================================

using Serilog;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using static D365Assistant.Core.Services.Tools.DataverseReader;

namespace D365Assistant.Core.Services.Tools;

public sealed record SolutionInfo(Guid Id, string Name, string UniqueName)
{
    public string Display => $"{Name} ({UniqueName})";
}

public sealed record TableInfo(Guid MetadataId, string LogicalName, string EntitySet, string Name, string PrimaryId, string PrimaryName)
{
    public string Display => string.IsNullOrEmpty(Name) ? LogicalName : $"{Name} ({LogicalName})";
}

public sealed record OptionInfo(int Value, string Label)
{
    public string Display => $"{Label} ({Value})";
}

public sealed record FieldInfo(string LogicalName, string Name, string Type, bool CanUpdate, List<OptionInfo>? Options)
{
    public string Display => string.IsNullOrEmpty(Name) ? LogicalName : $"{Name} ({LogicalName})";
}

/// <summary>Condição do filtro: operador é o de FetchXML (eq, ne, like, null, ...).</summary>
public sealed record Condition(string Field, string Operator, string Value);

public sealed record BulkFailure(Guid Id, string Error);

public sealed class BulkUpdateService(HttpClient http, IExternalAuthService auth)
{
    /// <summary>Teto do FetchXML numa página só; também o limite combinado por execução.</summary>
    public const int MaxRecords = 5000;
    public const int BatchSize = 100;
    private const int MaxRetries = 5;

    /// <summary>Tipos que a ferramenta sabe filtrar e gravar. Lookup só no filtro (valor = GUID).</summary>
    private static readonly HashSet<string> Supported =
        ["String", "Memo", "Integer", "BigInt", "Decimal", "Double", "Money", "Boolean", "DateTime", "Picklist", "State", "Status", "Lookup", "Owner", "Customer"];
    private static readonly HashSet<string> LookupTypes = ["Lookup", "Owner", "Customer"];

    private readonly DataverseReader _reader = new(http, auth, "BulkUpdate");

    /// <summary>Esperas entre tentativas; os testes trocam por zero.</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    // ── Metadados ─────────────────────────────────────────────────────────────

    public async Task<List<SolutionInfo>> ListSolutionsAsync(string environmentUrl, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var rows = await _reader.GetAllAsync(env,
            $"{api}/solutions?$select=solutionid,friendlyname,uniquename&$filter=isvisible eq true&$orderby=friendlyname asc", ct);
        return rows.Select(r => new SolutionInfo(Guid.Parse(Str(r, "solutionid")), Str(r, "friendlyname"), Str(r, "uniquename"))).ToList();
    }

    /// <summary>Tabelas da solução (componentes tipo 1) ou todas, se solutionId for null.</summary>
    public async Task<List<TableInfo>> ListTablesAsync(string environmentUrl, Guid? solutionId, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var all = await _reader.GetAllAsync(env,
            $"{api}/EntityDefinitions?$select=MetadataId,LogicalName,EntitySetName,DisplayName,PrimaryIdAttribute,PrimaryNameAttribute", ct);
        var tables = all
            .Where(e => Str(e, "EntitySetName").Length > 0)
            .Select(e => new TableInfo(Guid.Parse(Str(e, "MetadataId")), Str(e, "LogicalName"), Str(e, "EntitySetName"),
                                       Label(e, "DisplayName"), Str(e, "PrimaryIdAttribute"), Str(e, "PrimaryNameAttribute")));
        if (solutionId is { } sid)
        {
            var comps = await _reader.GetAllAsync(env,
                $"{api}/solutioncomponents?$select=objectid&$filter=_solutionid_value eq {sid} and componenttype eq 1", ct);
            var ids = comps.Select(c => Guid.Parse(Str(c, "objectid"))).ToHashSet();
            tables = tables.Where(t => ids.Contains(t.MetadataId));
        }
        return tables.OrderBy(t => t.Display, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<List<FieldInfo>> ListFieldsAsync(string environmentUrl, string logicalName, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var baseUrl = $"{api}/EntityDefinitions(LogicalName='{logicalName}')/Attributes";
        var attrs = await _reader.GetAllAsync(env,
            $"{baseUrl}?$select=LogicalName,DisplayName,AttributeType,IsValidForUpdate,IsValidForRead,AttributeOf", ct);

        // Opções só vêm pelo tipo derivado; uma chamada por tipo.
        var options = new Dictionary<string, List<OptionInfo>>();
        foreach (var cast in new[] { "PicklistAttributeMetadata", "StateAttributeMetadata", "StatusAttributeMetadata" })
            foreach (var a in await _reader.GetAllAsync(env,
                         $"{baseUrl}/Microsoft.Dynamics.CRM.{cast}?$select=LogicalName&$expand=OptionSet($select=Options)", ct))
                if (a.TryGetProperty("OptionSet", out var os) && os.ValueKind == JsonValueKind.Object
                    && os.TryGetProperty("Options", out var opts))
                    options[Str(a, "LogicalName")] = opts.EnumerateArray()
                        .Select(o => new OptionInfo(Int(o, "Value") ?? 0, Label(o, "Label"))).ToList();

        return attrs
            .Where(a => Supported.Contains(Str(a, "AttributeType"))
                        && Bool(a, "IsValidForRead")
                        && (!a.TryGetProperty("AttributeOf", out var of) || of.ValueKind == JsonValueKind.Null))
            .Select(a =>
            {
                var name = Str(a, "LogicalName");
                var type = Str(a, "AttributeType");
                var opts = type == "Boolean" ? [new OptionInfo(1, "Sim"), new OptionInfo(0, "Não")] : options.GetValueOrDefault(name);
                return new FieldInfo(name, Label(a, "DisplayName"), type,
                                     Bool(a, "IsValidForUpdate") && !LookupTypes.Contains(type), opts);
            })
            .OrderBy(f => f.Display, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    // ── Filtro e prévia ───────────────────────────────────────────────────────

    /// <summary>
    /// Monta o FetchXML da prévia. Com customFetch, usa o filtro e os joins dele,
    /// mas troca as colunas da entidade raiz pelas que a ferramenta precisa.
    /// count = limite + 1 para saber se o filtro passou do limite.
    /// </summary>
    public static string BuildFetch(TableInfo table, IEnumerable<Condition> conditions, string? customFetch,
                                    IEnumerable<string> columns, int limit)
    {
        XElement entity;
        XDocument doc;
        if (!string.IsNullOrWhiteSpace(customFetch))
        {
            doc = XDocument.Parse(customFetch);
            entity = doc.Root?.Element("entity") ?? throw new ArgumentException("FetchXML sem <entity>.");
            if (!string.Equals((string?)entity.Attribute("name"), table.LogicalName, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"O FetchXML é de \"{entity.Attribute("name")?.Value}\", mas a tabela escolhida é \"{table.LogicalName}\".");
            entity.Elements("attribute").Remove();
            entity.Elements("all-attributes").Remove();
            entity.Elements("order").Remove();
            // Agregação e paginação próprias mudariam quais linhas voltam.
            doc.Root!.Attribute("aggregate")?.Remove();
            doc.Root.Attribute("page")?.Remove();
            doc.Root.Attribute("top")?.Remove();
        }
        else
        {
            entity = new XElement("entity", new XAttribute("name", table.LogicalName));
            doc = new XDocument(new XElement("fetch", entity));
            var filter = new XElement("filter", new XAttribute("type", "and"));
            foreach (var c in conditions)
            {
                var cond = new XElement("condition", new XAttribute("attribute", c.Field), new XAttribute("operator", c.Operator));
                if (c.Operator is not ("null" or "not-null"))
                    cond.Add(new XAttribute("value", c.Operator is "like" or "not-like" ? $"%{c.Value}%" : NormalizeFilterValue(c.Value)));
                filter.Add(cond);
            }
            if (filter.HasElements) entity.AddFirst(filter);
        }

        doc.Root!.SetAttributeValue("count", limit + 1);
        doc.Root.SetAttributeValue("no-lock", "true");
        foreach (var col in columns.Prepend(table.PrimaryId).Append(table.PrimaryName)
                                   .Where(c => !string.IsNullOrEmpty(c)).Distinct().Reverse())
            entity.AddFirst(new XElement("attribute", new XAttribute("name", col)));
        return doc.Root.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>Datas digitadas em pt-BR (dd/MM/aaaa) viram aaaa-MM-dd; o resto passa igual.</summary>
    private static string NormalizeFilterValue(string v) =>
        DateTime.TryParseExact(v.Trim(), ["dd/MM/yyyy", "dd/MM/yyyy HH:mm"], CultureInfo.GetCultureInfo("pt-BR"), DateTimeStyles.None, out var d)
            ? d.ToString(d.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)
            : v.Trim();

    public async Task<List<JsonElement>> FetchAsync(string environmentUrl, TableInfo table, string fetchXml, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        using var doc = await _reader.GetJsonAsync(env, $"{api}/{table.EntitySet}?fetchXml={Uri.EscapeDataString(fetchXml)}", ct);
        return doc.RootElement.GetProperty("value").EnumerateArray().Select(e => e.Clone()).ToList();
    }

    // ── Valores ───────────────────────────────────────────────────────────────

    /// <summary>Texto da tela/backup → valor JSON do tipo do campo. Vazio limpa o campo.</summary>
    public static JsonNode? ToJson(FieldInfo f, string? text)
    {
        var s = text?.Trim() ?? "";
        if (s.Length == 0) return null;
        var inv = CultureInfo.InvariantCulture;
        var br = CultureInfo.GetCultureInfo("pt-BR");
        decimal Dec() => decimal.TryParse(s, NumberStyles.Number, inv, out var d) && !s.Contains(',') ? d
                       : decimal.TryParse(s, NumberStyles.Number, br, out d) ? d
                       : throw new FormatException($"\"{s}\" não é um número válido para {f.Display}.");
        return f.Type switch
        {
            "String" or "Memo" => JsonValue.Create(text),
            "Integer" or "Picklist" or "State" or "Status" => JsonValue.Create(int.TryParse(s, out var i) ? i
                : throw new FormatException($"\"{s}\" não é um número inteiro para {f.Display}.")),
            "BigInt" => JsonValue.Create(long.TryParse(s, out var l) ? l : throw new FormatException($"\"{s}\" não é um número para {f.Display}.")),
            "Decimal" or "Double" or "Money" => JsonValue.Create(Dec()),
            "Boolean" => JsonValue.Create(s is "1" or "true" or "True" or "Sim" ? true
                : s is "0" or "false" or "False" or "Não" ? false
                : throw new FormatException($"\"{s}\" não é Sim/Não para {f.Display}.")),
            "DateTime" => JsonValue.Create(DateTime.TryParse(s, br, DateTimeStyles.AssumeLocal, out var dt) || DateTime.TryParse(s, inv, DateTimeStyles.AssumeLocal, out dt)
                ? dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", inv)
                : throw new FormatException($"\"{s}\" não é uma data para {f.Display}.")),
            _ => throw new NotSupportedException($"O tipo {f.Type} não pode ser alterado por esta ferramenta."),
        };
    }

    /// <summary>Valor bruto do registro como texto (para o backup).</summary>
    public static string RawText(JsonElement record, string field) =>
        !record.TryGetProperty(field, out var v) ? ""
        : v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => "",
        };

    // ── Envio ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// PATCH de cada registro em lotes de 100 no $batch, sem changeset e com
    /// continue-on-error: um registro com erro não desfaz nem para os outros.
    /// </summary>
    public async Task<List<BulkFailure>> UpdateAsync(string environmentUrl, TableInfo table,
        IReadOnlyList<(Guid Id, JsonObject Body)> updates, IProgress<(int Done, int Failed)>? progress, CancellationToken ct)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var failures = new List<BulkFailure>();
        for (var i = 0; i < updates.Count; i += BatchSize)
        {
            ct.ThrowIfCancellationRequested();
            var batch = updates.Skip(i).Take(BatchSize).ToList();
            List<(int Status, string Error)> statuses;
            try { statuses = await SendBatchAsync(env, api, table, batch, ct); }
            catch (HttpRequestException ex)
            {
                // Lote recusado mesmo após as tentativas: marca o lote e segue com os próximos.
                statuses = batch.Select(_ => (0, ex.Message)).ToList();
            }
            for (var j = 0; j < batch.Count; j++)
                if (j >= statuses.Count || statuses[j].Status is < 200 or >= 300)
                    failures.Add(new BulkFailure(batch[j].Id, j < statuses.Count ? statuses[j].Error : "Sem resposta para este registro."));
            progress?.Report((i + batch.Count, failures.Count));
        }
        return failures;
    }

    private async Task<List<(int Status, string Error)>> SendBatchAsync(string env, string api, TableInfo table,
        List<(Guid Id, JsonObject Body)> batch, CancellationToken ct)
    {
        var boundary = $"batch_{Guid.NewGuid():N}";
        var body = BuildBatchBody(boundary, api, table.EntitySet, batch);
        for (var attempt = 0; ; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{api}/$batch")
            {
                Content = new StringContent(body, Encoding.UTF8),
            };
            req.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse($"multipart/mixed; boundary={boundary}");
            foreach (var (k, v) in await auth.GetHeadersAsync(env, ct))
                req.Headers.TryAddWithoutValidation(k, v);
            req.Headers.TryAddWithoutValidation("Prefer", "odata.continue-on-error");

            using var resp = await http.SendAsync(req, ct);
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (resp.IsSuccessStatusCode) return ParseBatchResponse(text);

            if (attempt < MaxRetries && resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                auth.InvalidateCache(env);
                continue;
            }
            if (attempt < MaxRetries && (resp.StatusCode == HttpStatusCode.TooManyRequests || (int)resp.StatusCode >= 500))
            {
                // Mesmo backoff do script original (5, 10, 20, 40, 80s), mas o Retry-After
                // do limite de proteção do Dataverse manda quando vier.
                var wait = resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5 * Math.Pow(2, attempt));
                Log.Warning("[BulkUpdate] {Status}, nova tentativa em {Wait}s", (int)resp.StatusCode, wait.TotalSeconds);
                await Delay(wait, ct);
                continue;
            }
            throw new HttpRequestException($"Dataverse {(int)resp.StatusCode}: {text[..Math.Min(300, text.Length)]}");
        }
    }

    public static string BuildBatchBody(string boundary, string api, string entitySet, IEnumerable<(Guid Id, JsonObject Body)> batch)
    {
        var sb = new StringBuilder();
        foreach (var (id, body) in batch)
        {
            sb.Append($"--{boundary}\r\n");
            sb.Append("Content-Type: application/http\r\nContent-Transfer-Encoding: binary\r\n\r\n");
            sb.Append($"PATCH {api}/{entitySet}({id}) HTTP/1.1\r\n");
            sb.Append("Content-Type: application/json\r\nIf-Match: *\r\n\r\n"); // If-Match: só atualiza, nunca cria
            sb.Append(body.ToJsonString()).Append("\r\n");
        }
        sb.Append($"--{boundary}--\r\n");
        return sb.ToString();
    }

    private static readonly Regex StatusLine = new(@"^HTTP/1\.1 (\d{3})", RegexOptions.Multiline);

    /// <summary>Status de cada parte da resposta, na ordem do pedido, com a mensagem de erro.</summary>
    public static List<(int Status, string Error)> ParseBatchResponse(string text)
    {
        var result = new List<(int, string)>();
        var parts = StatusLine.Matches(text);
        for (var i = 0; i < parts.Count; i++)
        {
            var status = int.Parse(parts[i].Groups[1].Value);
            var end = i + 1 < parts.Count ? parts[i + 1].Index : text.Length;
            var chunk = text[parts[i].Index..end];
            var error = "";
            if (status >= 300)
            {
                var m = Regex.Match(chunk, "\"message\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
                error = m.Success ? Regex.Unescape(m.Groups[1].Value) : $"HTTP {status}";
            }
            result.Add((status, error));
        }
        return result;
    }
}
