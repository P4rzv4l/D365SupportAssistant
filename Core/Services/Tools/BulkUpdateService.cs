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

/// <param name="DateBehavior">Para DateTime: UserLocal, DateOnly ou TimeZoneIndependent.</param>
/// <param name="Targets">Lookup gravável: tabelas de destino (CanUpdate fica false; só a importação grava lookup).</param>
public sealed record FieldInfo(string LogicalName, string Name, string Type, bool CanUpdate, List<OptionInfo>? Options, string? DateBehavior = null,
    List<string>? Targets = null)
{
    public string Display => string.IsNullOrEmpty(Name) ? LogicalName : $"{Name} ({LogicalName})";
}

/// <summary>Condição do filtro: operador é o de FetchXML (eq, ne, like, null, ...).</summary>
public sealed record Condition(string Field, string Operator, string Value, bool IsDate = false);

/// <param name="Index">Posição na lista enviada (criações não têm Id).</param>
public sealed record BulkFailure(Guid Id, int Index, string Error);

/// <summary>
/// Envio interrompido pelo usuário. Itens antes de Done tiveram resposta (falhas em Failures);
/// os InFlight seguintes estavam no lote em andamento e podem ou não ter sido gravados.
/// </summary>
public sealed class BulkCancelledException(int done, int inFlight, List<BulkFailure> failures) : OperationCanceledException
{
    public int Done { get; } = done;
    public int InFlight { get; } = inFlight;
    public List<BulkFailure> Failures { get; } = failures;
}

/// <summary>Registros do filtro; More = o filtro pega mais do que o limite.</summary>
public sealed record FetchResult(List<JsonElement> Records, bool More);

public sealed class BulkUpdateService(HttpClient http, IExternalAuthService auth)
{
    /// <summary>Teto do FetchXML numa página só; também o limite combinado por execução.</summary>
    public const int MaxRecords = 5000;
    public const int BatchSize = 100;
    /// <summary>
    /// O $batch aceita até 1000 operações, mas o Dataverse as executa uma a uma: lote maior
    /// não fica mais rápido, só demora mais por requisição (risco de timeout de 100s com
    /// plugins) e, se falhar, mais registros ficam para conferir. 500 mantém margem.
    /// </summary>
    public const int MaxBatchSize = 500;
    private const int MaxRetries = 5;

    /// <summary>Tipos que a ferramenta sabe filtrar e gravar. Lookup só no filtro (valor = GUID).</summary>
    private static readonly HashSet<string> Supported =
        ["String", "Memo", "Integer", "BigInt", "Decimal", "Double", "Money", "Boolean", "DateTime", "Picklist", "State", "Status", "Lookup", "Owner", "Customer"];
    private static readonly HashSet<string> LookupTypes = ["Lookup", "Owner", "Customer"];

    private static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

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

        // Data só, fuso fixo ou hora local mudam o formato que a API aceita.
        var behaviors = new Dictionary<string, string>();
        foreach (var a in await _reader.GetAllAsync(env,
                     $"{baseUrl}/Microsoft.Dynamics.CRM.DateTimeAttributeMetadata?$select=LogicalName,Format,DateTimeBehavior", ct))
        {
            var b = a.TryGetProperty("DateTimeBehavior", out var dtb) && dtb.ValueKind == JsonValueKind.Object ? Str(dtb, "Value") : "";
            behaviors[Str(a, "LogicalName")] = b.Length > 0 ? b : Str(a, "Format") == "DateOnly" ? "DateOnly" : "UserLocal";
        }

        var targets = new Dictionary<string, List<string>>();
        foreach (var a in await _reader.GetAllAsync(env, $"{baseUrl}/Microsoft.Dynamics.CRM.LookupAttributeMetadata?$select=LogicalName,Targets", ct))
            if (a.TryGetProperty("Targets", out var tg) && tg.ValueKind == JsonValueKind.Array)
                targets[Str(a, "LogicalName")] = tg.EnumerateArray().Select(t => t.GetString() ?? "").Where(t => t.Length > 0).ToList();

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
                                     Bool(a, "IsValidForUpdate") && !LookupTypes.Contains(type), opts, behaviors.GetValueOrDefault(name),
                                     LookupTypes.Contains(type) && Bool(a, "IsValidForUpdate") ? targets.GetValueOrDefault(name) : null);
            })
            .OrderBy(f => f.Display, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    // ── Filtro e prévia ───────────────────────────────────────────────────────

    /// <summary>
    /// Monta o FetchXML. Com customFetch, usa o filtro e os joins dele, mas troca
    /// as colunas da entidade raiz pelas que a ferramenta precisa.
    /// </summary>
    public static string BuildFetch(TableInfo table, IEnumerable<Condition> conditions, string? customFetch,
                                    IEnumerable<string> columns, int limit)
    {
        XElement entity;
        XDocument doc;
        if (customFetch is not null)
        {
            if (string.IsNullOrWhiteSpace(customFetch))
                throw new ArgumentException("Cole o FetchXML ou desmarque a opção para usar as condições.");
            doc = XDocument.Parse(customFetch);
            entity = doc.Root?.Element("entity") ?? throw new ArgumentException("FetchXML sem <entity>.");
            if (!string.Equals((string?)entity.Attribute("name"), table.LogicalName, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"O FetchXML é de \"{entity.Attribute("name")?.Value}\", mas a tabela escolhida é \"{table.LogicalName}\".");
            // Filtro dentro de join outer não restringe a tabela principal: pegaria registros demais.
            if (entity.Descendants("link-entity").Any(l => (string?)l.Attribute("link-type") == "outer" && l.Element("filter") is not null))
                throw new ArgumentException("O FetchXML tem filtro dentro de um link-entity \"outer\", que não limita os registros. Use link-type=\"inner\" ou filtre na tabela principal.");
            entity.Elements("attribute").Remove();
            entity.Elements("all-attributes").Remove();
            entity.Elements("order").Remove();
            // Agregação e paginação próprias mudariam quais linhas voltam.
            foreach (var a in new[] { "aggregate", "page", "top", "paging-cookie" })
                doc.Root!.Attribute(a)?.Remove();
            doc.Root!.SetAttributeValue("distinct", "true"); // join 1:N repetiria o registro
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
                    cond.Add(new XAttribute("value", c.Operator switch
                    {
                        "like" or "not-like" => $"%{EscapeLike(c.Value.Trim())}%",
                        "begins-with" => EscapeLike(c.Value.Trim()),
                        _ when c.IsDate => NormalizeDate(c.Value),
                        _ => c.Value.Trim(),
                    }));
                filter.Add(cond);
            }
            if (filter.HasElements) entity.AddFirst(filter);
        }

        doc.Root!.SetAttributeValue("count", limit);
        doc.Root.SetAttributeValue("no-lock", "true");
        foreach (var col in columns.Prepend(table.PrimaryId).Append(table.PrimaryName)
                                   .Where(c => !string.IsNullOrEmpty(c)).Distinct().Reverse())
            entity.AddFirst(new XElement("attribute", new XAttribute("name", col)));
        return doc.Root.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>% _ [ são curingas no like; entre colchetes viram texto.</summary>
    private static string EscapeLike(string v) => Regex.Replace(v, @"[%_\[]", "[$0]");

    /// <summary>Datas digitadas em pt-BR (dd/MM/aaaa) viram aaaa-MM-dd; o resto passa igual.</summary>
    private static string NormalizeDate(string v) =>
        DateTime.TryParseExact(v.Trim(), ["dd/MM/yyyy", "dd/MM/yyyy HH:mm"], Br, DateTimeStyles.None, out var d)
            ? d.ToString(d.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-ddTHH:mm:ss", Inv)
            : v.Trim();

    public async Task<FetchResult> FetchAsync(string environmentUrl, TableInfo table, string fetchXml, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        // Sem maxpagesize: ele cortaria a página do FetchXML antes do count.
        using var doc = await _reader.GetJsonAsync(env, $"{api}/{table.EntitySet}?fetchXml={Uri.EscapeDataString(fetchXml)}", ct,
            "odata.include-annotations=\"*\"");
        var more = doc.RootElement.TryGetProperty("@Microsoft.Dynamics.CRM.morerecords", out var m) && m.ValueKind == JsonValueKind.True;
        var records = doc.RootElement.GetProperty("value").EnumerateArray().Select(e => e.Clone()).ToList();
        return new FetchResult(records, more);
    }

    // ── Valores ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Texto → valor JSON do tipo do campo. Vazio limpa o campo.
    /// fromBackup: o texto veio do backup (formato invariante); senão, digitado em pt-BR.
    /// </summary>
    public static JsonNode? ToJson(FieldInfo f, string? text, bool fromBackup = false)
    {
        if (f.Type is "String" or "Memo") return string.IsNullOrEmpty(text) ? null : JsonValue.Create(text);
        var s = text?.Trim() ?? "";
        if (s.Length == 0) return null;
        FormatException Bad(string what) => new($"\"{s}\" não é {what} para {f.Display}.");
        return f.Type switch
        {
            "Integer" or "Picklist" or "State" or "Status" => JsonValue.Create(int.TryParse(s, NumberStyles.Integer, Inv, out var i) ? i : throw Bad("um número inteiro")),
            "BigInt" => JsonValue.Create(long.TryParse(s, NumberStyles.Integer, Inv, out var l) ? l : throw Bad("um número inteiro")),
            "Decimal" or "Money" => JsonValue.Create(Number(s, fromBackup) ?? throw Bad(NumberHint)),
            "Double" => JsonValue.Create(fromBackup && double.TryParse(s, NumberStyles.Float, Inv, out var dbl) ? dbl
                : (double?)Number(s, false) ?? throw Bad(NumberHint)),
            "Boolean" => JsonValue.Create(s is "1" or "true" or "True" or "Sim" ? true
                : s is "0" or "false" or "False" or "Não" ? false
                : throw Bad("Sim/Não")),
            "DateTime" => JsonValue.Create(Date(f, s) ?? throw Bad("uma data (dd/MM/aaaa)")),
            _ => throw new NotSupportedException($"O tipo {f.Type} não pode ser alterado por esta ferramenta."),
        };
    }

    private const string NumberHint = "um número (use vírgula para decimais, ex.: 1234,50)";

    /// <summary>
    /// Na tela, "1.234" é ambíguo (mil ou um vírgula dois?), então só vírgula decimal
    /// é aceita. No backup o formato é sempre invariante.
    /// </summary>
    private static decimal? Number(string s, bool fromBackup)
    {
        if (fromBackup) return decimal.TryParse(s, NumberStyles.Float, Inv, out var b) ? b : null;
        if (s.Contains('.') && !s.Contains(',')) return null;
        return decimal.TryParse(s, NumberStyles.Number, Br, out var d) ? d : null;
    }

    private static string? Date(FieldInfo f, string s)
    {
        string[] formats = ["dd/MM/yyyy", "dd/MM/yyyy HH:mm", "dd/MM/yyyy HH:mm:ss"];
        // Data digitada (pt-BR) ou ISO vinda do backup; RoundtripKind mantém o "Z" como UTC.
        if (!DateTime.TryParseExact(s, formats, Br, DateTimeStyles.None, out var d)
            && !DateTime.TryParse(s, Inv, DateTimeStyles.RoundtripKind, out d))
            return null;
        return f.DateBehavior switch
        {
            "DateOnly" => d.ToString("yyyy-MM-dd", Inv),
            // Fuso fixo: o relógio é gravado como está, sem conversão.
            "TimeZoneIndependent" => d.ToString("yyyy-MM-ddTHH:mm:ss", Inv),
            _ => (d.Kind == DateTimeKind.Utc ? d : DateTime.SpecifyKind(d, DateTimeKind.Local).ToUniversalTime()).ToString("yyyy-MM-ddTHH:mm:ssZ", Inv),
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
    /// ETag: só grava se o registro não mudou desde a leitura ("*" = qualquer versão).
    /// </summary>
    public async Task<List<BulkFailure>> UpdateAsync(string environmentUrl, TableInfo table,
        IReadOnlyList<(Guid Id, JsonObject Body, string ETag)> updates, IProgress<(int Done, int Failed)>? progress, CancellationToken ct,
        int batchSize = BatchSize)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var failures = new List<BulkFailure>();
        batchSize = Math.Clamp(batchSize, 1, MaxBatchSize);
        for (var i = 0; i < updates.Count; i += batchSize)
        {
            if (ct.IsCancellationRequested) throw new BulkCancelledException(i, 0, failures);
            var batch = updates.Skip(i).Take(batchSize).ToList();
            List<(int Status, string Error)> statuses;
            try { statuses = await SendBatchAsync(env, api, table, batch, ct); }
            catch (HttpRequestException ex)
            {
                // Lote recusado mesmo após as tentativas: marca o lote e segue com os próximos.
                statuses = batch.Select(_ => (0, ex.Message)).ToList();
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                // Timeout do HttpClient: o Dataverse pode ter gravado parte do lote, então não repete.
                statuses = batch.Select(_ => (0, "Tempo esgotado: o lote pode ter sido gravado. Confira este registro.")).ToList();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw new BulkCancelledException(i, batch.Count, failures);
            }
            for (var j = 0; j < batch.Count; j++)
                if (j >= statuses.Count || statuses[j].Status is < 200 or >= 300)
                    failures.Add(new BulkFailure(batch[j].Id, i + j, j >= statuses.Count ? "Sem resposta para este registro."
                        : statuses[j].Status == 412 ? "Registro mudou depois da leitura (ou não existe neste ambiente); não foi alterado."
                        : statuses[j].Error));
            progress?.Report((i + batch.Count, failures.Count));
        }
        return failures;
    }

    private async Task<List<(int Status, string Error)>> SendBatchAsync(string env, string api, TableInfo table,
        List<(Guid Id, JsonObject Body, string ETag)> batch, CancellationToken ct)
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
                var wait = resp.Headers.RetryAfter?.Delta
                           ?? (resp.Headers.RetryAfter?.Date is { } at ? at - DateTimeOffset.UtcNow : (TimeSpan?)null)
                           ?? TimeSpan.FromSeconds(5 * Math.Pow(2, attempt));
                if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
                Log.Warning("[BulkUpdate] {Status}, nova tentativa em {Wait}s", (int)resp.StatusCode, wait.TotalSeconds);
                await Delay(wait, ct);
                continue;
            }
            throw new HttpRequestException($"Dataverse {(int)resp.StatusCode}: {text[..Math.Min(300, text.Length)]}");
        }
    }

    public static string BuildBatchBody(string boundary, string api, string entitySet, IEnumerable<(Guid Id, JsonObject Body, string ETag)> batch)
    {
        var sb = new StringBuilder();
        foreach (var (id, body, etag) in batch)
        {
            sb.Append($"--{boundary}\r\n");
            sb.Append("Content-Type: application/http\r\nContent-Transfer-Encoding: binary\r\n\r\n");
            // Sem Id = criar (POST); ETag vazio = PATCH sem If-Match, que cria se não existir (upsert).
            sb.Append(id == Guid.Empty ? $"POST {api}/{entitySet} HTTP/1.1\r\n" : $"PATCH {api}/{entitySet}({id}) HTTP/1.1\r\n");
            // If-Match nunca deixa o PATCH criar registro; com ETag, também não sobrescreve mudança alheia.
            sb.Append(id == Guid.Empty || etag.Length == 0 ? "Content-Type: application/json\r\n\r\n" : $"Content-Type: application/json\r\nIf-Match: {etag}\r\n\r\n");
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
