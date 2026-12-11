// =============================================================================
//  SolutionCheckerService.cs — Saúde da solução: exporta a solução (não
//  gerenciada), manda para a API do Power Apps checker (o mesmo motor do
//  "Solution checker" do maker portal), espera a análise e lê o SARIF.
//  Docs: learn.microsoft.com/power-platform/alm/checker-api/overview
// =============================================================================

using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static D365Assistant.Core.Services.Tools.DataverseReader;

namespace D365Assistant.Core.Services.Tools;

public sealed record CheckerIssue(string Severity, string Rule, string Component, string Location, string Message, string HelpUrl);

public sealed record CheckerSummary(int Critical, int High, int Medium, int Low, int Informational)
{
    public override string ToString() =>
        $"{Critical} crítico(s) · {High} alto(s) · {Medium} médio(s) · {Low} baixo(s) · {Informational} informativo(s)";
}

public sealed record CheckerResult(string Status, CheckerSummary Summary, List<CheckerIssue> Issues);

public sealed class SolutionCheckerService(HttpClient http, IExternalAuthService auth, SolutionAlmService alm)
{
    // O App ID URI do recurso termina com "/", por isso o "//.default".
    public const string Scope = "https://api.advisor.powerapps.com//.default";
    /// <summary>Conjunto de regras "Solution Checker" (o mesmo do maker portal).</summary>
    public const string SolutionCheckerRuleSet = "0ad12346-e108-40b8-a956-9a8f95ea18c9";
    public static TimeSpan PollEvery { get; set; } = TimeSpan.FromSeconds(15);

    public static readonly string[] Geographies =
    [
        "unitedstates", "southamerica", "europe", "asia", "australia", "japan", "india", "canada", "unitedkingdom",
        "france", "germany", "unitedarabemirates", "switzerland", "southafrica", "korea", "norway", "singapore", "sweden", "poland", "italy",
    ];

    /// <summary>Geografia do checker pela URL do Dataverse (crm2 = América do Sul, crm4 = Europa...).</summary>
    public static string GeographyFor(string environmentUrl)
    {
        var host = Uri.TryCreate(environmentUrl.Trim(), UriKind.Absolute, out var u) ? u.Host : environmentUrl;
        var region = host.Split('.').ElementAtOrDefault(1) ?? "crm";
        return region switch
        {
            "crm2" => "southamerica", "crm3" => "canada", "crm4" => "europe", "crm5" => "asia", "crm6" => "australia",
            "crm7" => "japan", "crm8" => "india", "crm11" => "unitedkingdom", "crm12" => "france", "crm14" => "southafrica",
            "crm15" => "unitedarabemirates", "crm16" => "germany", "crm17" => "switzerland", "crm19" => "norway",
            "crm20" => "singapore", "crm21" => "korea", "crm22" => "sweden",
            _ => "unitedstates",
        };
    }

    public async Task<CheckerResult> RunAsync(string environmentUrl, string uniqueName, string geography,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var zip = await alm.ExportAsync(environmentUrl, uniqueName, managed: false, progress, ct);
        var baseUrl = $"https://{geography}.api.advisor.powerapps.com";
        var headers = await auth.GetResourceHeadersAsync(environmentUrl, Scope, ct);
        var tenant = TenantOf(headers["Authorization"]);
        var correlation = Guid.NewGuid().ToString();

        HttpRequestMessage Req(HttpMethod m, string url, HttpContent? content = null)
        {
            var r = new HttpRequestMessage(m, url) { Content = content };
            foreach (var (k, v) in headers) r.Headers.TryAddWithoutValidation(k, v);
            r.Headers.TryAddWithoutValidation("x-ms-tenant-id", tenant);
            r.Headers.TryAddWithoutValidation("x-ms-correlation-id", correlation);
            return r;
        }

        // 1. Upload do .zip (até 30 MB) → URLs SAS
        progress?.Report($"Enviando {uniqueName}.zip para o checker ({zip.Length / 1024} KB)...");
        var file = new ByteArrayContent(zip);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        var form = new MultipartFormDataContent { { file, $"{uniqueName}.zip", $"{uniqueName}.zip" } };
        using var up = await SendAsync(Req(HttpMethod.Post, $"{baseUrl}/api/upload?api-version=1.0", form), ct);
        var sas = JsonSerializer.Deserialize<List<string>>(await up.Content.ReadAsStringAsync(ct)) ?? [];

        // 2. Pede a análise → 202 com o Location para acompanhar
        progress?.Report("Pedindo a análise...");
        var body = new JsonObject
        {
            ["ruleSets"] = new JsonArray(new JsonObject { ["id"] = SolutionCheckerRuleSet }),
            ["sasUriList"] = new JsonArray(sas.Select(s => (JsonNode)s).ToArray()),
        };
        using var an = await SendAsync(Req(HttpMethod.Post, $"{baseUrl}/api/analyze?api-version=1.0",
            new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")), ct);
        var status = an.Headers.Location?.OriginalString ?? throw new InvalidOperationException("O checker não devolveu o endereço de acompanhamento.");
        if (!status.StartsWith("http")) status = baseUrl + status;

        // 3. Acompanha até terminar (costuma levar de 1 a 5 minutos)
        while (true)
        {
            await Task.Delay(PollEvery, ct);
            using var st = await SendAsync(Req(HttpMethod.Get, status), ct);
            using var doc = JsonDocument.Parse(await st.Content.ReadAsStringAsync(ct));
            var r = doc.RootElement;
            var state = Str(r, "status");
            if (state == "Failed") throw new InvalidOperationException("A análise falhou no checker: " + (r.TryGetProperty("error", out var e) ? e.GetRawText() : "sem detalhes"));
            if (st.StatusCode == HttpStatusCode.Accepted || state == "InProgress")
            {
                progress?.Report($"Analisando... {Int(r, "progress") ?? 0}%");
                continue;
            }

            // 4. Baixa os relatórios (zip com SARIF) e junta os problemas
            progress?.Report("Lendo o relatório...");
            var issues = new List<CheckerIssue>();
            if (r.TryGetProperty("resultFileUris", out var files))
                foreach (var f in files.EnumerateArray())
                    issues.AddRange(ReadReportZip(await http.GetByteArrayAsync(f.GetString(), ct)));
            var s = r.TryGetProperty("issueSummary", out var sum) ? sum : default;
            int N(string p) => s.ValueKind == JsonValueKind.Object ? Int(s, p) ?? 0 : 0;
            return new CheckerResult(state, new CheckerSummary(N("criticalIssueCount"), N("highIssueCount"), N("mediumIssueCount"),
                N("lowIssueCount"), N("informationalIssueCount")), issues);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        using (req)
        {
            var resp = await http.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode) return resp;
            var text = await resp.Content.ReadAsStringAsync(ct);
            resp.Dispose();
            var hint = resp.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => " (sem permissão no checker para este tenant)",
                HttpStatusCode.RequestEntityTooLarge => " (o .zip passa de 30 MB)",
                _ => "",
            };
            throw new HttpRequestException($"Solution checker {(int)resp.StatusCode}{hint}: {text[..Math.Min(300, text.Length)]}", null, resp.StatusCode);
        }
    }

    /// <summary>tid do token (o checker pede o tenant no header x-ms-tenant-id).</summary>
    public static string TenantOf(string authorization)
    {
        var parts = authorization.Replace("Bearer ", "").Split('.');
        if (parts.Length < 2) throw new InvalidOperationException("Token inesperado: sem o tenant.");
        var payload = parts[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
        using var doc = JsonDocument.Parse(Convert.FromBase64String(payload));
        return Str(doc.RootElement, "tid");
    }

    public static List<CheckerIssue> ReadReportZip(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip));
        var issues = new List<CheckerIssue>();
        foreach (var entry in archive.Entries.Where(e => e.Name.EndsWith(".sarif", StringComparison.OrdinalIgnoreCase)
                                                         || e.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
        {
            using var reader = new StreamReader(entry.Open());
            issues.AddRange(ParseSarif(reader.ReadToEnd()));
        }
        return issues;
    }

    /// <summary>
    /// SARIF do checker → problemas. A severidade vem de properties.severity (Critical, High...)
    /// e, sem ela, do level (error/warning/note). Rótulo e link da regra vêm de tool.driver.rules.
    /// </summary>
    public static List<CheckerIssue> ParseSarif(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var issues = new List<CheckerIssue>();
        if (!doc.RootElement.TryGetProperty("runs", out var runs)) return issues;
        foreach (var run in runs.EnumerateArray())
        {
            var rules = new Dictionary<string, (string Name, string Help, string Severity)>();
            if (run.TryGetProperty("tool", out var tool) && tool.TryGetProperty("driver", out var driver) && driver.TryGetProperty("rules", out var rs))
                foreach (var rule in rs.EnumerateArray())
                    rules[Str(rule, "id")] = (Text(rule, "shortDescription") is { Length: > 0 } d ? d : Str(rule, "name"),
                                              Str(rule, "helpUri"), Prop(rule, "severity"));
            if (!run.TryGetProperty("results", out var results)) continue;
            foreach (var r in results.EnumerateArray())
            {
                var id = Str(r, "ruleId");
                var rule = rules.GetValueOrDefault(id);
                var sev = Prop(r, "severity") is { Length: > 0 } s ? s : rule.Severity is { Length: > 0 } rsv ? rsv
                    : Str(r, "level") switch { "error" => "High", "warning" => "Medium", "note" => "Low", _ => "Informational" };
                var (component, line) = ("", "");
                if (r.TryGetProperty("locations", out var locs) && locs.ValueKind == JsonValueKind.Array && locs.GetArrayLength() > 0
                    && locs[0].TryGetProperty("physicalLocation", out var phys))
                {
                    if (phys.TryGetProperty("artifactLocation", out var art)) component = Uri.UnescapeDataString(Str(art, "uri"));
                    if (phys.TryGetProperty("region", out var reg) && Int(reg, "startLine") is { } l) line = $"linha {l}";
                }
                if (component.Length == 0) component = Prop(r, "module") is { Length: > 0 } m ? m : Prop(r, "member");
                issues.Add(new CheckerIssue(sev, rule.Name is { Length: > 0 } n ? $"{n} ({id})" : id, component, line, Text(r, "message"), rule.Help));
            }
        }
        return issues;
    }

    private static string Text(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : Str(v, "text") : "";

    private static string Prop(JsonElement e, string name) =>
        e.TryGetProperty("properties", out var p) && p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v)
            ? v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.GetRawText() : "";
}
