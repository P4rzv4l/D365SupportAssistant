// =============================================================================
//  SolutionAlmService.cs — Soluções e ALM: comparar soluções entre dois
//  ambientes (componentes, versões, conteúdo de web resources), exportar e
//  importar (assíncrono, com incremento de versão e histórico local), checar
//  dependências e ver/editar variáveis de ambiente e connection references.
//
//  Os componentes vêm de msdyn_solutioncomponentsummaries (a mesma fonte do
//  maker portal), que já traz nome e tipo legíveis.
// =============================================================================

using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static D365Assistant.Core.Services.Tools.DataverseReader;

namespace D365Assistant.Core.Services.Tools;

public sealed record AlmSolution(Guid Id, string UniqueName, string FriendlyName, string Version, bool IsManaged)
{
    public string Kind => IsManaged ? "Gerenciada" : "Não gerenciada";
}

public sealed record SolutionComponent(int TypeCode, string Type, string Name, string DisplayName, Guid ObjectId)
{
    public string Key => $"{TypeCode}|{Name}".ToLowerInvariant();
    public string Title => DisplayName.Length > 0 && DisplayName != Name ? $"{DisplayName}  ({Name})" : Name;
}

/// <summary>Linha de comparação entre A e B. Status: "Só em A", "Só em B", "Versão diferente", "Conteúdo diferente", "Igual".</summary>
public sealed record CompareRow(string Type, string Name, string Status, string Detail, object? Tag = null);

public sealed record DependencyRow(string Type, string Name, string Solution, string Detail);

public sealed record EnvVarRow(Guid DefinitionId, Guid? ValueId, string SchemaName, string DisplayName, string Type,
    string DefaultValue, string? Value)
{
    public bool Missing => string.IsNullOrEmpty(Value) && string.IsNullOrEmpty(DefaultValue);
    public string Status => Missing ? "Sem valor" : Value is null ? "Padrão" : "Definido";
    public string Shown => Value ?? (DefaultValue.Length > 0 ? DefaultValue + "  (padrão)" : "—");
}

public sealed record ConnRefRow(Guid Id, string LogicalName, string DisplayName, string Connector, string? ConnectionId)
{
    public bool Missing => string.IsNullOrEmpty(ConnectionId);
    public string Status => Missing ? "Sem conexão" : "Ok";
    public string Shown => $"{Connector} · {(Missing ? "sem conexão" : ConnectionId)}";
}

public sealed record AlmHistoryEntry(DateTime When, string Action, string Environment, string Solution,
    string Version, bool Managed, string File, string Result);

public sealed class SolutionAlmService(HttpClient http, IExternalAuthService auth)
{
    private readonly DataverseReader _reader = new(http, auth, "ALM");

    /// <summary>Espera entre as consultas ao job de exportação/importação.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(5);

    // ── Soluções e componentes ────────────────────────────────────────────────

    public async Task<List<AlmSolution>> ListSolutionsAsync(string environmentUrl, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var url = $"{api}/solutions?$select=solutionid,uniquename,friendlyname,version,ismanaged" +
                  "&$filter=isvisible eq true&$orderby=friendlyname";
        return (await _reader.GetAllAsync(env, url, ct)).Select(ToSolution).ToList();
    }

    public async Task<List<SolutionComponent>> GetComponentsAsync(string environmentUrl, Guid solutionId, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        const string select = "&$select=msdyn_componenttype,msdyn_componenttypename,msdyn_name,msdyn_displayname,msdyn_schemaname,msdyn_objectid";
        List<JsonElement> items;
        // A tabela virtual aceita o GUID com ou sem aspas conforme a versão: tenta os dois.
        try { items = await _reader.GetAllAsync(env, $"{api}/msdyn_solutioncomponentsummaries?$filter=msdyn_solutionid eq {solutionId}{select}", ct); }
        catch (HttpRequestException) { items = await _reader.GetAllAsync(env, $"{api}/msdyn_solutioncomponentsummaries?$filter=msdyn_solutionid eq '{solutionId}'{select}", ct); }
        return items.Select(c =>
        {
            var code = Int(c, "msdyn_componenttype") ?? 0;
            var schema = Str(c, "msdyn_schemaname");
            return new SolutionComponent(code,
                Str(c, "msdyn_componenttypename") is { Length: > 0 } t ? t : TypeName(code),
                schema.Length > 0 ? schema : Str(c, "msdyn_name"),
                Str(c, "msdyn_displayname"),
                Guid.TryParse(Str(c, "msdyn_objectid"), out var id) ? id : Guid.Empty);
        }).OrderBy(c => c.Type).ThenBy(c => c.Name).ToList();
    }

    /// <summary>Soluções dos dois ambientes lado a lado (Tag = (AlmSolution? A, AlmSolution? B)).</summary>
    public async Task<List<CompareRow>> CompareSolutionListsAsync(string envA, string envB, string labelA, string labelB, CancellationToken ct = default)
    {
        var a = await ListSolutionsAsync(envA, ct);
        var b = await ListSolutionsAsync(envB, ct);
        return CompareSolutionLists(a, b, labelA, labelB);
    }

    public static List<CompareRow> CompareSolutionLists(List<AlmSolution> a, List<AlmSolution> b, string labelA, string labelB)
    {
        var byB = b.ToDictionary(s => s.UniqueName, StringComparer.OrdinalIgnoreCase);
        var rows = new List<CompareRow>();
        foreach (var sa in a)
        {
            byB.Remove(sa.UniqueName, out var sb);
            var status = sb is null ? $"Só em {labelA}" : sa.Version != sb.Version ? "Versão diferente" : "Igual";
            var detail = sb is null ? $"{labelA} {sa.Version}" : $"{labelA} {sa.Version}  ·  {labelB} {sb.Version}";
            rows.Add(new CompareRow(sa.Kind, sa.FriendlyName, status, detail, (sa, sb)));
        }
        foreach (var sb in byB.Values)
            rows.Add(new CompareRow(sb.Kind, sb.FriendlyName, $"Só em {labelB}", $"{labelB} {sb.Version}", ((AlmSolution?)null, sb)));
        return [.. rows.OrderBy(r => r.Status == "Igual").ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Componentes da solução nos dois ambientes. Web resources presentes nos dois têm o
    /// conteúdo comparado (Tag = (conteúdo A, conteúdo B) quando diferem).
    /// </summary>
    public async Task<List<CompareRow>> CompareComponentsAsync(string envA, AlmSolution solA, string envB, AlmSolution solB,
        string labelA, string labelB, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        progress?.Report("Lendo componentes...");
        var a = await GetComponentsAsync(envA, solA.Id, ct);
        var b = await GetComponentsAsync(envB, solB.Id, ct);
        var rows = CompareComponents(a, b, labelA, labelB);

        var wrs = rows.Where(r => r.Status == "Igual" && r.Tag is SolutionComponent { TypeCode: WebResourceType }).ToList();
        for (var i = 0; i < wrs.Count; i++)
        {
            progress?.Report($"Comparando web resources ({i + 1}/{wrs.Count})...");
            var name = wrs[i].Name;
            var ca = await GetWebResourceTextAsync(envA, name, ct);
            var cb = await GetWebResourceTextAsync(envB, name, ct);
            if (ca != cb)
                rows[rows.IndexOf(wrs[i])] = wrs[i] with { Status = "Conteúdo diferente", Detail = "Clique duas vezes para ver o diff", Tag = (ca, cb) };
        }
        return [.. rows.OrderBy(r => r.Status == "Igual").ThenBy(r => r.Type).ThenBy(r => r.Name)];
    }

    public const int WebResourceType = 61;

    public static List<CompareRow> CompareComponents(List<SolutionComponent> a, List<SolutionComponent> b, string labelA, string labelB)
    {
        var byB = new Dictionary<string, SolutionComponent>();
        foreach (var c in b) byB.TryAdd(c.Key, c);
        var rows = new List<CompareRow>();
        foreach (var ca in a)
        {
            var inB = byB.Remove(ca.Key);
            rows.Add(new CompareRow(ca.Type, ca.Name, inB ? "Igual" : $"Só em {labelA}", ca.DisplayName, ca));
        }
        rows.AddRange(byB.Values.Select(cb => new CompareRow(cb.Type, cb.Name, $"Só em {labelB}", cb.DisplayName, cb)));
        return rows;
    }

    private async Task<string> GetWebResourceTextAsync(string environmentUrl, string name, CancellationToken ct)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var filter = Uri.EscapeDataString($"name eq '{name.Replace("'", "''")}'");
        var list = await _reader.GetAllAsync(env, $"{api}/webresourceset?$select=content&$filter={filter}", ct);
        var b64 = list.Count > 0 ? Str(list[0], "content") : "";
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(b64)); }
        catch (FormatException) { return b64; }
    }

    // ── Exportar / importar ───────────────────────────────────────────────────

    /// <summary>1.0.0.3 → 1.0.0.4 (versões com menos de 4 partes são completadas).</summary>
    public static string IncrementVersion(string version)
    {
        var parts = (version ?? "").Split('.').Select(p => int.TryParse(p, out var n) ? n : 0).ToList();
        while (parts.Count < 4) parts.Add(0);
        parts[^1]++;
        return string.Join('.', parts.Take(4));
    }

    public async Task SetVersionAsync(string environmentUrl, Guid solutionId, string version, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var body = new JsonObject { ["version"] = version }.ToJsonString();
        (await _reader.SendJsonAsync(env, HttpMethod.Patch, $"{api}/solutions({solutionId})", body, ct))?.Dispose();
    }

    /// <summary>Exporta pelo ExportSolutionAsync (não esbarra no timeout do HTTP) e devolve o .zip.</summary>
    public async Task<byte[]> ExportAsync(string environmentUrl, string uniqueName, bool managed,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var body = new JsonObject { ["SolutionName"] = uniqueName, ["Managed"] = managed }.ToJsonString();
        Guid opId, jobId;
        using (var doc = await _reader.SendJsonAsync(env, HttpMethod.Post, $"{api}/ExportSolutionAsync", body, ct)
                         ?? throw new InvalidOperationException("ExportSolutionAsync não devolveu o job."))
        {
            opId = Guid.Parse(Str(doc.RootElement, "AsyncOperationId"));
            jobId = Guid.Parse(Str(doc.RootElement, "ExportJobId"));
        }
        await WaitAsyncOperationAsync(env, api, opId, "Exportando", progress, ct);

        progress?.Report("Baixando o arquivo...");
        var dl = new JsonObject { ["ExportJobId"] = jobId.ToString() }.ToJsonString();
        using var file = await _reader.SendJsonAsync(env, HttpMethod.Post, $"{api}/DownloadSolutionExportData", dl, ct)
                         ?? throw new InvalidOperationException("Download do export veio vazio.");
        return Convert.FromBase64String(Str(file.RootElement, "ExportSolutionFile"));
    }

    public async Task ImportAsync(string environmentUrl, byte[] zip, bool overwrite, bool publishWorkflows,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var body = new JsonObject
        {
            ["CustomizationFile"] = Convert.ToBase64String(zip),
            ["OverwriteUnmanagedCustomizations"] = overwrite,
            ["PublishWorkflows"] = publishWorkflows,
        }.ToJsonString();
        Guid opId;
        using (var doc = await _reader.SendJsonAsync(env, HttpMethod.Post, $"{api}/ImportSolutionAsync", body, ct)
                         ?? throw new InvalidOperationException("ImportSolutionAsync não devolveu o job."))
            opId = Guid.Parse(Str(doc.RootElement, "AsyncOperationId"));
        await WaitAsyncOperationAsync(env, api, opId, "Importando", progress, ct);
    }

    private async Task WaitAsyncOperationAsync(string env, string api, Guid id, string verb, IProgress<string>? progress, CancellationToken ct)
    {
        var started = DateTime.Now;
        while (true)
        {
            await Task.Delay(PollInterval, ct);
            using var doc = await _reader.GetJsonAsync(env, $"{api}/asyncoperations({id})?$select=statecode,statuscode,message,friendlymessage", ct);
            var r = doc.RootElement;
            if (Int(r, "statecode") == 3) // Concluído
            {
                if (Int(r, "statuscode") == 30) return; // Sucesso
                var msg = Str(r, "friendlymessage") is { Length: > 0 } f ? f : Str(r, "message");
                throw new InvalidOperationException($"{verb} falhou: {(msg.Length > 0 ? msg : "status " + Int(r, "statuscode"))}");
            }
            progress?.Report($"{verb}... {(int)(DateTime.Now - started).TotalSeconds}s");
        }
    }

    // Histórico local: uma linha JSON por operação, em %LOCALAPPDATA%\D365SupportAssistant\Solucoes.
    public static string HistoryDir => Path.Combine(Settings.AppPaths.DataDir, "Solucoes");
    private static string HistoryFile => Path.Combine(HistoryDir, "historico.jsonl");

    public static void AppendHistory(AlmHistoryEntry e)
    {
        Directory.CreateDirectory(HistoryDir);
        File.AppendAllText(HistoryFile, JsonSerializer.Serialize(e) + Environment.NewLine);
    }

    public static List<AlmHistoryEntry> ReadHistory()
    {
        if (!File.Exists(HistoryFile)) return [];
        var list = new List<AlmHistoryEntry>();
        foreach (var line in File.ReadAllLines(HistoryFile))
        {
            try { if (JsonSerializer.Deserialize<AlmHistoryEntry>(line) is { } e) list.Add(e); }
            catch (JsonException) { } // linha corrompida não derruba o histórico
        }
        list.Reverse();
        return list;
    }

    // ── Dependências ──────────────────────────────────────────────────────────

    /// <summary>O que depende do componente (impede a remoção).</summary>
    public Task<List<DependencyRow>> DependentsAsync(string environmentUrl, SolutionComponent c, CancellationToken ct = default)
    {
        var (_, api) = ParseEnvironment(environmentUrl);
        return ReadDependenciesAsync(environmentUrl,
            $"{api}/RetrieveDependenciesForDelete(ObjectId=@id,ComponentType=@t)?@id={c.ObjectId}&@t={c.TypeCode}",
            "dependent", ct);
    }

    /// <summary>Componentes de que a solução precisa e que não estão nela (o que falharia no import).</summary>
    public Task<List<DependencyRow>> MissingDependenciesAsync(string environmentUrl, string uniqueName, CancellationToken ct = default)
    {
        var (_, api) = ParseEnvironment(environmentUrl);
        var name = Uri.EscapeDataString($"'{uniqueName.Replace("'", "''")}'");
        return ReadDependenciesAsync(environmentUrl,
            $"{api}/RetrieveMissingDependencies(SolutionUniqueName=@s)?@s={name}", "required", ct);
    }

    private async Task<List<DependencyRow>> ReadDependenciesAsync(string environmentUrl, string url, string side, CancellationToken ct)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        using var doc = await _reader.GetJsonAsync(env, url, ct);
        var items = doc.RootElement.TryGetProperty("EntityCollection", out var ec) && ec.ValueKind == JsonValueKind.Array ? ec
                  : doc.RootElement.TryGetProperty("value", out var v) ? v : default;
        if (items.ValueKind != JsonValueKind.Array) return [];

        var rows = new List<DependencyRow>();
        var names = new Dictionary<string, (string, string)>();
        var solutions = new Dictionary<string, string>();
        foreach (var d in items.EnumerateArray().Take(300)) // shortcut: só as 300 primeiras, cada uma custa 1-2 leituras
        {
            var objId = Str(d, $"{side}componentobjectid");
            var type = Int(d, $"{side}componenttype") ?? 0;
            var baseSol = Str(d, $"{side}componentbasesolutionid");
            var key = $"{baseSol}|{objId}";
            if (!names.TryGetValue(key, out var n))
            {
                n = await ResolveNameAsync(env, api, baseSol, objId, ct);
                names[key] = n;
            }
            if (!solutions.TryGetValue(baseSol, out var sol))
                solutions[baseSol] = sol = await SolutionNameAsync(env, api, baseSol, ct);
            var typeName = n.Item2.Length > 0 ? n.Item2 : Formatted(d, $"{side}componenttype") is { Length: > 0 } f ? f : TypeName(type);
            rows.Add(new DependencyRow(typeName, n.Item1.Length > 0 ? n.Item1 : objId, sol, Formatted(d, "dependencytype")));
        }
        return [.. rows.OrderBy(r => r.Type).ThenBy(r => r.Name)];
    }

    private async Task<(string Name, string Type)> ResolveNameAsync(string env, string api, string solutionId, string objectId, CancellationToken ct)
    {
        if (!Guid.TryParse(solutionId, out var sid) || !Guid.TryParse(objectId, out var oid)) return ("", "");
        // O tipo de msdyn_objectid varia entre versões da API: tenta como GUID e como texto.
        foreach (var id in new[] { oid.ToString(), $"'{oid}'" })
        try
        {
            var list = await _reader.GetAllAsync(env,
                $"{api}/msdyn_solutioncomponentsummaries?$filter=msdyn_solutionid eq {sid} and msdyn_objectid eq {id}" +
                "&$select=msdyn_name,msdyn_displayname,msdyn_componenttypename", ct);
            if (list.Count == 0) return ("", "");
            var dn = Str(list[0], "msdyn_displayname");
            var nm = Str(list[0], "msdyn_name");
            return (dn.Length > 0 && dn != nm ? $"{dn}  ({nm})" : nm, Str(list[0], "msdyn_componenttypename"));
        }
        catch (HttpRequestException) { } // nome é só cosmético: sem ele, mostra o GUID
        return ("", "");
    }

    private async Task<string> SolutionNameAsync(string env, string api, string solutionId, CancellationToken ct)
    {
        if (!Guid.TryParse(solutionId, out var sid)) return "";
        try
        {
            using var doc = await _reader.GetJsonAsync(env, $"{api}/solutions({sid})?$select=friendlyname", ct);
            return Str(doc.RootElement, "friendlyname");
        }
        catch (HttpRequestException) { return ""; }
    }

    // ── Variáveis de ambiente e connection references ─────────────────────────

    public async Task<List<EnvVarRow>> GetEnvironmentVariablesAsync(string environmentUrl, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var url = $"{api}/environmentvariabledefinitions?$select=environmentvariabledefinitionid,schemaname,displayname,type,defaultvalue" +
                  "&$expand=environmentvariabledefinition_environmentvariablevalue($select=environmentvariablevalueid,value)";
        return (await _reader.GetAllAsync(env, url, ct)).Select(d =>
        {
            JsonElement? val = d.TryGetProperty("environmentvariabledefinition_environmentvariablevalue", out var vs)
                               && vs.ValueKind == JsonValueKind.Array && vs.GetArrayLength() > 0 ? vs[0] : null;
            return new EnvVarRow(
                Guid.Parse(Str(d, "environmentvariabledefinitionid")),
                val is { } v1 && Guid.TryParse(Str(v1, "environmentvariablevalueid"), out var vid) ? vid : null,
                Str(d, "schemaname"),
                Str(d, "displayname"),
                Formatted(d, "type"),
                Str(d, "defaultvalue"),
                val is { } v2 ? Str(v2, "value") : null);
        }).OrderBy(r => !r.Missing).ThenBy(r => r.SchemaName).ToList();
    }

    /// <summary>Grava o valor atual (cria o registro de valor se ainda não existir).</summary>
    public async Task SetEnvironmentVariableAsync(string environmentUrl, EnvVarRow row, string value, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        if (row.ValueId is { } id)
        {
            var body = new JsonObject { ["value"] = value }.ToJsonString();
            (await _reader.SendJsonAsync(env, HttpMethod.Patch, $"{api}/environmentvariablevalues({id})", body, ct))?.Dispose();
        }
        else
        {
            var body = new JsonObject
            {
                ["schemaname"] = row.SchemaName,
                ["value"] = value,
                ["EnvironmentVariableDefinitionId@odata.bind"] = $"/environmentvariabledefinitions({row.DefinitionId})",
            }.ToJsonString();
            (await _reader.SendJsonAsync(env, HttpMethod.Post, $"{api}/environmentvariablevalues", body, ct))?.Dispose();
        }
    }

    public async Task<List<ConnRefRow>> GetConnectionReferencesAsync(string environmentUrl, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var url = $"{api}/connectionreferences?$select=connectionreferenceid,connectionreferencelogicalname,connectionreferencedisplayname,connectorid,connectionid";
        return (await _reader.GetAllAsync(env, url, ct)).Select(c => new ConnRefRow(
            Guid.Parse(Str(c, "connectionreferenceid")),
            Str(c, "connectionreferencelogicalname"),
            Str(c, "connectionreferencedisplayname"),
            Str(c, "connectorid").Split('/').Last(), // /providers/Microsoft.PowerApps/apis/shared_x → shared_x
            Str(c, "connectionid") is { Length: > 0 } cid ? cid : null))
            .OrderBy(r => !r.Missing).ThenBy(r => r.LogicalName).ToList();
    }

    public async Task SetConnectionAsync(string environmentUrl, Guid connectionReferenceId, string connectionId, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var body = new JsonObject { ["connectionid"] = connectionId.Trim() }.ToJsonString();
        (await _reader.SendJsonAsync(env, HttpMethod.Patch, $"{api}/connectionreferences({connectionReferenceId})", body, ct))?.Dispose();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static AlmSolution ToSolution(JsonElement s) => new(
        Guid.Parse(Str(s, "solutionid")), Str(s, "uniquename"), Str(s, "friendlyname"), Str(s, "version"), Bool(s, "ismanaged"));

    public static string TypeName(int code) => code switch
    {
        1 => "Tabela", 2 => "Coluna", 3 => "Relacionamento", 9 => "Conjunto de opções", 10 => "Relacionamento",
        20 => "Security role", 26 => "View", 29 => "Processo", 36 => "Modelo de e-mail", 59 => "Gráfico",
        60 => "Formulário", 61 => "Web resource", 62 => "Mapa do site", 63 => "Função de conexão",
        66 => "Controle personalizado", 70 => "Perfil de segurança de campo", 80 => "App", 90 => "Plugin type",
        91 => "Plugin assembly", 92 => "Plugin step", 95 => "Service endpoint", 300 => "Canvas app",
        371 => "Conector", 380 => "Variável de ambiente", 381 => "Valor de variável",
        _ => $"Tipo {code}",
    };
}
