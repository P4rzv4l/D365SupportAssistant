// =============================================================================
//  CustomizationService.cs — Edição de customizações: conteúdo de web resources
//  (com histórico local de versões), ribbon/comandos de uma tabela (via solução
//  temporária, como o Ribbon Workbench) e colunas em várias views de uma vez.
//  Toda gravação termina em PublishXml; a confirmação fica na tela.
// =============================================================================

using D365Assistant.Core.Services.Tools.Ribbon;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using static D365Assistant.Core.Services.Tools.DataverseReader;

namespace D365Assistant.Core.Services.Tools;

public sealed record WebResourceVersion(DateTime When, string File)
{
    public string Label => When.ToString("dd/MM/yyyy HH:mm:ss");
}

/// <summary>Comando do ribbon com as regras que ele usa.</summary>
public sealed record RibbonCommand(string Id, string EnableRules, string DisplayRules, string Actions, bool Custom)
{
    public string Origin => Custom ? "Customizado" : "Padrão";
    public string Rules => $"Habilitar: {(EnableRules.Length > 0 ? EnableRules : "—")}   ·   Exibir: {(DisplayRules.Length > 0 ? DisplayRules : "—")}";
}

/// <summary>Ribbon de uma tabela como está no ambiente: o diff editável e o ribbon completo, só leitura.</summary>
public sealed record RibbonDocument(string Table, string DiffXml, string FullXml, int BaseLanguage, List<int> Languages);

public sealed record RibbonSolution(Guid Id, string Name, string Prefix);
public sealed record RibbonTable(string LogicalName, string DisplayName, Guid MetadataId);

/// <summary>Document: o ribbon relido depois de publicar (null se a leitura falhou). Verified: ficou igual ao enviado.</summary>
public sealed record RibbonSaveResult(RibbonDocument? Document, bool Verified);

public sealed class RibbonConflictException() : Exception("O ribbon mudou no ambiente depois que você o carregou.");

public sealed record SavedView(Guid Id, string Name, int QueryType, string LayoutXml, string FetchXml, bool Customizable)
{
    public string Kind => QueryType switch
    {
        0 => "Pública", 1 => "Pesquisa avançada", 2 => "Associada", 4 => "Pesquisa rápida", 64 => "Pesquisa (lookup)",
        _ => $"Tipo {QueryType}",
    };
}

public sealed class CustomizationService(HttpClient http, IExternalAuthService auth, SolutionAlmService alm)
{
    private readonly DataverseReader _reader = new(http, auth, "Customizacao");

    // ── Publicação ────────────────────────────────────────────────────────────

    public async Task PublishAsync(string environmentUrl, string innerXml, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var body = new JsonObject { ["ParameterXml"] = $"<importexportxml>{innerXml}</importexportxml>" }.ToJsonString();
        (await _reader.SendJsonAsync(env, HttpMethod.Post, $"{api}/PublishXml", body, ct))?.Dispose();
    }

    private static string EntityXml(string table) => $"<entities><entity>{System.Security.SecurityElement.Escape(table)}</entity></entities>";

    // ── Web resources ─────────────────────────────────────────────────────────

    public async Task<string> GetWebResourceTextAsync(string environmentUrl, string id, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        using var doc = await _reader.GetJsonAsync(env, $"{api}/webresourceset({id})?$select=content", ct);
        var b64 = Str(doc.RootElement, "content");
        return b64.Length == 0 ? "" : Encoding.UTF8.GetString(Convert.FromBase64String(b64));
    }

    /// <summary>Guarda a versão atual do servidor no histórico, grava o texto novo e publica.</summary>
    public async Task SaveWebResourceAsync(string environmentUrl, string id, string name, string text, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var current = await GetWebResourceTextAsync(environmentUrl, id, ct);
        SaveVersion(env, name, current);
        var body = new JsonObject { ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(text)) }.ToJsonString();
        (await _reader.SendJsonAsync(env, HttpMethod.Patch, $"{api}/webresourceset({id})", body, ct))?.Dispose();
        await PublishAsync(environmentUrl, $"<webresources><webresource>{{{id}}}</webresource></webresources>", ct);
    }

    // Histórico local: %LOCALAPPDATA%\D365SupportAssistant\<área>\<host>\<nome>\yyyyMMdd_HHmmss.txt
    public const string RibbonArea = "Ribbon";
    private const string WebResourceArea = "WebResources";

    private static string VersionDir(string environmentUrl, string name, string area)
    {
        var host = new Uri(environmentUrl).Host;
        var safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        return Path.Combine(Settings.AppPaths.DataDir, area, host, safe);
    }

    public static void SaveVersion(string environmentUrl, string name, string text, string area = WebResourceArea)
    {
        var dir = VersionDir(environmentUrl, name, area);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt"), text);
    }

    public static List<WebResourceVersion> ListVersions(string environmentUrl, string name, string area = WebResourceArea)
    {
        var dir = VersionDir(environmentUrl, name, area);
        if (!Directory.Exists(dir)) return [];
        return Directory.GetFiles(dir, "*.txt")
            .Select(f => DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyyMMdd_HHmmss", null,
                System.Globalization.DateTimeStyles.None, out var d) ? new WebResourceVersion(d, f) : null)
            .OfType<WebResourceVersion>()
            .OrderByDescending(v => v.When).ToList();
    }

    // ── Ribbon ────────────────────────────────────────────────────────────────

    /// <summary>Soluções não gerenciadas (com o prefixo do publicador) e tabelas personalizáveis do ambiente.</summary>
    public async Task<(List<RibbonSolution> Solutions, List<RibbonTable> Tables)> LoadRibbonCatalogAsync(string environmentUrl, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var solutions = (await _reader.GetAllAsync(env, $"{api}/solutions?$select=solutionid,friendlyname" +
                "&$expand=publisherid($select=customizationprefix)&$filter=ismanaged eq false and isvisible eq true&$orderby=friendlyname", ct))
            .Select(s => new RibbonSolution(Guid.Parse(Str(s, "solutionid")), Str(s, "friendlyname"),
                s.TryGetProperty("publisherid", out var p) && p.ValueKind == JsonValueKind.Object ? Str(p, "customizationprefix") : ""))
            .ToList();
        var tables = (await _reader.GetAllAsync(env, $"{api}/EntityDefinitions?$select=LogicalName,DisplayName,MetadataId,IsCustomizable,IsIntersect", ct))
            .Where(t => !Bool(t, "IsIntersect") && t.TryGetProperty("IsCustomizable", out var c) && c.ValueKind == JsonValueKind.Object && Bool(c, "Value"))
            .Select(t => new RibbonTable(Str(t, "LogicalName"), Label(t, "DisplayName"), Guid.Parse(Str(t, "MetadataId"))))
            .Where(t => t.DisplayName.Length > 0)
            .OrderBy(t => t.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
        return (solutions, tables);
    }

    /// <summary>MetadataIds das tabelas que estão na solução.</summary>
    public async Task<HashSet<Guid>> GetSolutionTablesAsync(string environmentUrl, Guid solutionId, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        return (await _reader.GetAllAsync(env,
                $"{api}/solutioncomponents?$select=objectid&$filter=_solutionid_value eq {solutionId} and componenttype eq 1", ct))
            .Select(c => Guid.Parse(Str(c, "objectid"))).ToHashSet();
    }

    /// <summary>Id e tipo de um web resource pelo nome (null se não existe).</summary>
    public async Task<D365Assistant.Core.Models.WebResource.WebResource?> FindWebResourceAsync(string environmentUrl, string name, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var rows = await _reader.GetAllAsync(env, $"{api}/webresourceset?$select=webresourceid,name,webresourcetype" +
                                                  $"&$filter=name eq '{Uri.EscapeDataString(name.Replace("'", "''"))}'", ct);
        return rows.Select(r => new D365Assistant.Core.Models.WebResource.WebResource
        {
            WebResourceId = Str(r, "webresourceid"), Name = Str(r, "name"), TypeCode = Int(r, "webresourcetype") ?? 0,
        }).FirstOrDefault();
    }

    /// <summary>Lê o RibbonDiffXml da tabela, o ribbon completo (RetrieveEntityRibbon) e os idiomas do ambiente.</summary>
    public async Task<RibbonDocument> LoadRibbonAsync(string environmentUrl, string table, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        table = table.Trim().ToLowerInvariant();
        var diff = ReadRibbonDiff(await ExportTableAsync(environmentUrl, table, progress, ct));
        progress?.Report("Lendo o ribbon completo...");
        var full = await RetrieveRibbonXmlAsync(env, api, table, ct);
        var org = await _reader.GetAllAsync(env, $"{api}/organizations?$select=languagecode", ct);
        var baseLanguage = org.Count > 0 ? Int(org[0], "languagecode") ?? 1033 : 1033;
        using var provisioned = await _reader.GetJsonAsync(env, $"{api}/RetrieveProvisionedLanguages()", ct);
        var languages = provisioned.RootElement.TryGetProperty("RetrieveProvisionedLanguages", out var l) && l.ValueKind == JsonValueKind.Array
            ? l.EnumerateArray().Select(x => x.GetInt32()).ToList() : [baseLanguage];
        return new RibbonDocument(table, diff, full, baseLanguage, languages);
    }

    /// <summary>Exporta a tabela (sem subcomponentes) numa solução temporária, apagada em seguida.</summary>
    private async Task<byte[]> ExportTableAsync(string environmentUrl, string table, IProgress<string>? progress, CancellationToken ct)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        using var meta = await _reader.GetJsonAsync(env, $"{api}/EntityDefinitions(LogicalName='{Uri.EscapeDataString(table)}')?$select=MetadataId", ct);
        progress?.Report("Criando solução temporária...");
        var (solutionId, uniqueName) = await CreateTempSolutionAsync(env, api, ct);
        try
        {
            var add = new JsonObject
            {
                ["ComponentId"] = Str(meta.RootElement, "MetadataId"), ["ComponentType"] = 1, ["SolutionUniqueName"] = uniqueName,
                ["AddRequiredComponents"] = false, ["DoNotIncludeSubcomponents"] = true,
            }.ToJsonString();
            (await _reader.SendJsonAsync(env, HttpMethod.Post, $"{api}/AddSolutionComponent", add, ct))?.Dispose();
            return await alm.ExportAsync(environmentUrl, uniqueName, false, progress, ct);
        }
        finally { await DeleteSolutionAsync(env, api, solutionId); }
    }

    /// <summary>
    /// Publica o diff novo. Antes relê o ambiente: se o ribbon mudou desde que foi carregado, para com
    /// RibbonConflictException (a menos que overwrite); e guarda um backup do que está lá. Depois
    /// confere o resultado e repete a importação uma vez se ela não surtiu efeito.
    /// </summary>
    public async Task<RibbonSaveResult> SaveRibbonAsync(string environmentUrl, RibbonDocument loaded, string newDiffXml, bool overwrite,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        RibbonDraft.ParseDiff(newDiffXml); // XML inválido para aqui, antes de mexer no ambiente
        var (env, api) = ParseEnvironment(environmentUrl);
        progress?.Report("Conferindo se o ribbon mudou...");
        var zip = await ExportTableAsync(environmentUrl, loaded.Table, progress, ct);
        var current = ReadRibbonDiff(zip);
        if (!overwrite && !RibbonDraft.Same(current, loaded.DiffXml)) throw new RibbonConflictException();
        SaveVersion(env, loaded.Table, current, RibbonArea);

        RibbonDocument? after = null;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            await ImportRibbonAsync(environmentUrl, loaded.Table, ReplaceRibbonDiff(zip, newDiffXml), progress, ct);
            progress?.Report("Conferindo o que foi publicado...");
            // Já está publicado: falha de leitura aqui não pode parecer falha de publicação.
            try { after = await LoadRibbonAsync(environmentUrl, loaded.Table, progress, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Serilog.Log.Warning(ex, "[Customizacao] Ribbon publicado, mas a conferência falhou");
                return new RibbonSaveResult(null, false);
            }
            if (RibbonDraft.Same(after.DiffXml, newDiffXml)) return new RibbonSaveResult(after, true);
            // Só repete se nada mudou lá. Se mudou, alguém pode ter publicado nesse meio tempo: repetir apagaria.
            if (!RibbonDraft.Same(after.DiffXml, current)) break;
        }
        return new RibbonSaveResult(after, false);
    }

    private async Task ImportRibbonAsync(string environmentUrl, string table, byte[] zip, IProgress<string>? progress, CancellationToken ct)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        try
        {
            await alm.ImportAsync(environmentUrl, zip, overwrite: true, publishWorkflows: false, progress, ct);
            progress?.Report("Publicando...");
            await PublishAsync(environmentUrl, EntityXml(table), ct);
        }
        finally
        {
            // A importação recria a solução temporária; os componentes ficam, só o registro some.
            try
            {
                var name = Uri.EscapeDataString($"'{SolutionUniqueName(zip).Replace("'", "''")}'");
                foreach (var s in await _reader.GetAllAsync(env, $"{api}/solutions?$select=solutionid&$filter=uniquename eq {name}", ct))
                    await DeleteSolutionAsync(env, api, Guid.Parse(Str(s, "solutionid")));
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "[Customizacao] Solução temporária do ribbon não foi apagada"); }
        }
    }

    private async Task<(Guid Id, string UniqueName)> CreateTempSolutionAsync(string env, string api, CancellationToken ct)
    {
        var pubs = await _reader.GetAllAsync(env, $"{api}/publishers?$select=publisherid&$filter=startswith(uniquename,'DefaultPublisher')", ct);
        if (pubs.Count == 0) throw new InvalidOperationException("Publicador padrão do ambiente não encontrado.");
        var uniqueName = "GrimorioRibbon" + DateTime.Now.ToString("yyyyMMddHHmmssfff");
        var body = new JsonObject
        {
            ["uniquename"] = uniqueName, ["friendlyname"] = "Grimório (temporária, ribbon)", ["version"] = "1.0.0.0",
            ["publisherid@odata.bind"] = $"/publishers({Str(pubs[0], "publisherid")})",
        }.ToJsonString();
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{api}/solutions")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        foreach (var (k, v) in await auth.GetHeadersAsync(env, ct)) req.Headers.TryAddWithoutValidation(k, v);
        using var resp = await http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Dataverse {(int)resp.StatusCode}: {await resp.Content.ReadAsStringAsync(ct)}");
        // OData-EntityId: .../solutions(guid)
        var location = resp.Headers.TryGetValues("OData-EntityId", out var v1) ? v1.First() : resp.Headers.Location?.ToString() ?? "";
        var id = Guid.Parse(location[(location.LastIndexOf('(') + 1)..location.LastIndexOf(')')]);
        return (id, uniqueName);
    }

    private async Task DeleteSolutionAsync(string env, string api, Guid id)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Delete, $"{api}/solutions({id})");
            foreach (var (k, v) in await auth.GetHeadersAsync(env)) req.Headers.TryAddWithoutValidation(k, v);
            (await http.SendAsync(req)).Dispose();
        }
        catch (Exception ex) { Serilog.Log.Warning(ex, "[Customizacao] Solução temporária {Id} não foi apagada", id); }
    }

    private async Task<string> RetrieveRibbonXmlAsync(string env, string api, string table, CancellationToken ct)
    {
        using var doc = await _reader.GetJsonAsync(env,
            $"{api}/RetrieveEntityRibbon(EntityName=@e,RibbonLocationFilter=@f)?@e='{Uri.EscapeDataString(table)}'&@f=Microsoft.Dynamics.CRM.RibbonLocationFilters'All'", ct);
        var bytes = Convert.FromBase64String(Str(doc.RootElement, "CompressedEntityXml"));
        using var archive = new ZipArchive(new MemoryStream(bytes));
        using var reader = new StreamReader(archive.Entries[0].Open());
        return await reader.ReadToEndAsync(ct);
    }

    public static string ReadRibbonDiff(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip));
        using var stream = archive.GetEntry("customizations.xml")!.Open();
        var diff = XDocument.Load(stream).Descendants("RibbonDiffXml").FirstOrDefault();
        return diff?.ToString() ?? "<RibbonDiffXml />";
    }

    public static byte[] ReplaceRibbonDiff(byte[] zip, string newDiffXml)
    {
        var replacement = XElement.Parse(newDiffXml); // XML inválido para aqui, antes de mexer no ambiente
        if (replacement.Name != "RibbonDiffXml") throw new InvalidOperationException("O XML precisa começar com <RibbonDiffXml>.");
        using var ms = new MemoryStream();
        ms.Write(zip);
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = archive.GetEntry("customizations.xml")!;
            XDocument doc;
            using (var s = entry.Open()) doc = XDocument.Load(s);
            var entity = doc.Descendants("Entities").First().Element("Entity")!;
            var old = entity.Element("RibbonDiffXml");
            if (old is null) entity.Add(replacement); else old.ReplaceWith(replacement);
            entry.Delete();
            using var w = archive.CreateEntry("customizations.xml").Open();
            doc.Save(w);
        }
        return ms.ToArray();
    }

    private static string SolutionUniqueName(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip));
        using var s = archive.GetEntry("solution.xml")!.Open();
        return XDocument.Load(s).Descendants("UniqueName").First().Value;
    }

    /// <summary>Comandos do ribbon completo com suas regras; os que aparecem no diff são "Customizado".</summary>
    public static List<RibbonCommand> ParseCommands(string fullRibbonXml, string diffXml)
    {
        var custom = XElement.Parse(diffXml).Descendants("CommandDefinition").Select(c => (string?)c.Attribute("Id")).ToHashSet();
        string Ids(XElement c, string container, string rule) =>
            string.Join(", ", c.Element(container)?.Elements(rule).Select(r => (string?)r.Attribute("Id")) ?? []);
        var all = XDocument.Parse(fullRibbonXml).Descendants("CommandDefinition")
            .Concat(XElement.Parse(diffXml).Descendants("CommandDefinition"));
        return all
            .GroupBy(c => (string?)c.Attribute("Id") ?? "").Select(g => g.Last()) // o diff vem por último e vence
            .Select(c => new RibbonCommand((string?)c.Attribute("Id") ?? "",
                Ids(c, "EnableRules", "EnableRule"), Ids(c, "DisplayRules", "DisplayRule"),
                string.Join(", ", c.Element("Actions")?.Elements().Select(a => (string?)a.Attribute("FunctionName") ?? a.Name.LocalName) ?? []),
                custom.Contains((string?)c.Attribute("Id"))))
            .OrderBy(c => !c.Custom).ThenBy(c => c.Id).ToList();
    }

    // ── Views em massa ────────────────────────────────────────────────────────

    public async Task<List<SavedView>> ListViewsAsync(string environmentUrl, string table, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var t = Uri.EscapeDataString(table.Trim().ToLowerInvariant().Replace("'", "''"));
        var rows = await _reader.GetAllAsync(env,
            $"{api}/savedqueries?$select=savedqueryid,name,querytype,layoutxml,fetchxml,iscustomizable" +
            $"&$filter=returnedtypecode eq '{t}' and statecode eq 0&$orderby=name", ct);
        return rows.Select(r => new SavedView(Guid.Parse(Str(r, "savedqueryid")), Str(r, "name"), Int(r, "querytype") ?? 0,
                Str(r, "layoutxml"), Str(r, "fetchxml"),
                r.TryGetProperty("iscustomizable", out var c) && c.ValueKind == JsonValueKind.Object && Bool(c, "Value")))
            .Where(v => v.LayoutXml.Length > 0)
            .ToList();
    }

    /// <summary>Põe a coluna no fim do grid (layoutxml) e no select da consulta (fetchxml). Null se já está.</summary>
    public static (string Layout, string Fetch)? AddColumn(string layoutXml, string fetchXml, string column, int width)
    {
        var layout = XElement.Parse(layoutXml);
        var row = layout.Descendants("row").First();
        if (row.Elements("cell").Any(c => string.Equals((string?)c.Attribute("name"), column, StringComparison.OrdinalIgnoreCase)))
            return null;
        row.Add(new XElement("cell", new XAttribute("name", column), new XAttribute("width", width)));

        var fetch = XElement.Parse(fetchXml);
        var entity = fetch.Element("entity")!;
        if (!entity.Elements("attribute").Any(a => string.Equals((string?)a.Attribute("name"), column, StringComparison.OrdinalIgnoreCase)))
        {
            var attr = new XElement("attribute", new XAttribute("name", column));
            // attribute antes de order/filter/link-entity, como o editor de views grava
            if (entity.Elements("attribute").LastOrDefault() is { } last) last.AddAfterSelf(attr); else entity.AddFirst(attr);
        }
        return (layout.ToString(SaveOptions.DisableFormatting), fetch.ToString(SaveOptions.DisableFormatting));
    }

    /// <summary>Grava a coluna nas views escolhidas e publica a tabela. Devolve (atualizadas, já tinham, erros).</summary>
    public async Task<(int Updated, int Skipped, List<string> Errors)> AddColumnToViewsAsync(string environmentUrl, string table,
        IReadOnlyList<SavedView> views, string column, int width, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        int updated = 0, skipped = 0;
        var errors = new List<string>();
        foreach (var v in views)
        {
            progress?.Report($"Atualizando {v.Name} ({updated + skipped + errors.Count + 1}/{views.Count})...");
            try
            {
                if (AddColumn(v.LayoutXml, v.FetchXml, column, width) is not { } x) { skipped++; continue; }
                var body = new JsonObject { ["layoutxml"] = x.Layout, ["fetchxml"] = x.Fetch }.ToJsonString();
                (await _reader.SendJsonAsync(env, HttpMethod.Patch, $"{api}/savedqueries({v.Id})", body, ct))?.Dispose();
                updated++;
            }
            catch (Exception ex) { errors.Add($"{v.Name}: {ex.Message}"); }
        }
        if (updated > 0)
        {
            progress?.Report("Publicando...");
            await PublishAsync(environmentUrl, EntityXml(table.Trim().ToLowerInvariant()), ct);
        }
        return (updated, skipped, errors);
    }
}
